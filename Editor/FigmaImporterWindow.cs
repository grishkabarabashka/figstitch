// ============================================================
//  FigmaImporterWindow.cs  —  Figma Unity Importer
//
//  Main orchestrator EditorWindow.
//  Open via  Tools > Figma Importer > Open Importer
//
//  Pipeline (all async/await, no EditorCoroutines):
//    1  Start bridge server if needed
//    2  Send export command to Figma plugin
//    3  Wait for plugin to finish exporting PNGs + manifest
//    4  Apply texture import settings
//    5  Build uGUI hierarchy in scene
// ============================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUnityImporter
{
    public class FigmaImporterWindow : EditorWindow
    {
        [MenuItem("Tools/Figma Importer/Open Importer", priority = 0)]
        public static void Open()
        {
            var win = GetWindow<FigmaImporterWindow>(
                utility: false, title: "Figma Importer", focus: true);
            win.minSize = new Vector2(480, 560);
            win.Show();
        }

        // ── Window state ───────────────────────────────────────

        private float  _scale;
        private string _outputFolder;
        private Canvas _targetCanvas;

        private CancellationTokenSource _cts;
        private bool   _isRunning;
        private float  _progress;
        private string _statusMessage = "Ready.";

        private readonly List<LogEntry> _log = new List<LogEntry>(64);
        private Vector2 _logScrollPos;

        // ── Lifecycle ──────────────────────────────────────────

        private void OnEnable()
        {
            _scale        = FigmaImporterSettings.LoadScale();
            _outputFolder = FigmaImporterSettings.LoadOutputFolder();
        }

        private void OnDisable() => CancelPipeline();

        // ── GUI ────────────────────────────────────────────────

        private void OnGUI()
        {
            DrawHeader();
            DrawModeInfo();
            DrawProgressBar();
            EditorGUILayout.Space(4);
            DrawActionButtons();
            EditorGUILayout.Space(6);
            DrawLogPanel();
        }

        // ── GUI sections ───────────────────────────────────────

        private void DrawHeader()
        {
            EditorGUILayout.Space(6);
            var style = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize  = 15,
                alignment = TextAnchor.MiddleCenter,
            };
            EditorGUILayout.LabelField("🎨  Figma Unity Importer", style, GUILayout.Height(28));
            EditorGUILayout.LabelField(
                "Classifies Figma nodes by keyword and builds the uGUI hierarchy.",
                EditorStyles.centeredGreyMiniLabel);
            DrawSeparator();
        }

        private void DrawModeInfo()
        {
            string modeDesc = "Figma → Unity: Click 'Import' below. Unity sends a command to the Figma plugin, " +
                  "waits for PNGs, then builds the uGUI hierarchy non-destructively.\n\n" +
                  "Unity → Figma: Start the bridge server below, open the Figma plugin, right-click any UI object " +
                  "in your scene hierarchy, and select 'Figma Importer / Export to Figma'.";

            EditorGUILayout.BeginHorizontal();

            bool isRunning = FigmaBridgeProcess.IsProcessRunning();
            string status  = isRunning ? "Running" : "Stopped";
            EditorGUILayout.LabelField($"Bridge Server: {status}", EditorStyles.boldLabel, GUILayout.Width(160));

            if (isRunning)
            {
                if (GUILayout.Button("Stop", GUILayout.Width(60)))
                    FigmaBridgeProcess.Stop();
            }
            else
            {
                if (GUILayout.Button("Start", GUILayout.Width(60)))
                    _ = FigmaBridgeProcess.EnsureRunningAsync(
                        FigmaImporterSettings.LoadBridgeUrl(),
                        Path.GetDirectoryName(Application.dataPath));
            }

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Settings…", GUILayout.Width(80)))
                FigmaImporterSettings.OpenSettings();

            EditorGUILayout.EndHorizontal();

            DrawSeparator();

            EditorGUILayout.LabelField(modeDesc, EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(4);

            DrawKeywordLegend();

            DrawSeparator();

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                new GUIContent("Target Canvas",
                    "Optional. Drag an existing Canvas here. Leave blank to auto-create one."),
                GUILayout.Width(110));
            _targetCanvas = (Canvas)EditorGUILayout.ObjectField(
                _targetCanvas, typeof(Canvas), allowSceneObjects: true);
            EditorGUILayout.EndHorizontal();

            DrawSeparator();
        }

        private void DrawProgressBar()
        {
            string label = _isRunning ? _statusMessage : "Idle";
            Rect   rect  = GUILayoutUtility.GetRect(18, 22, "TextField");
            EditorGUI.ProgressBar(rect, _progress, label);
        }

        private void DrawActionButtons()
        {
            bool canRun = !_isRunning;

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            using (new EditorGUI.DisabledGroupScope(!canRun))
            {
                var runStyle = new GUIStyle(GUI.skin.button)
                    { fontStyle = FontStyle.Bold, fontSize = 13 };

                if (GUILayout.Button("▶  Run Import", runStyle,
                    GUILayout.Width(150), GUILayout.Height(32)))
                    StartPipeline();
            }

            GUILayout.Space(12);

            using (new EditorGUI.DisabledGroupScope(!_isRunning))
            {
                if (GUILayout.Button("⏹  Cancel",
                    GUILayout.Width(90), GUILayout.Height(32)))
                    CancelPipeline();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawLogPanel()
        {
            DrawSeparator();
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear Log", GUILayout.Width(90))) _log.Clear();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField("Log", EditorStyles.boldLabel);

            EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            _logScrollPos = EditorGUILayout.BeginScrollView(
                _logScrollPos, "box", GUILayout.ExpandHeight(true));

            foreach (var entry in _log)
            {
                var style = new GUIStyle(EditorStyles.miniLabel)
                {
                    wordWrap = true,
                    normal   = { textColor = entry.Color },
                };
                EditorGUILayout.LabelField(entry.Text, style);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private static void DrawKeywordLegend()
        {
            DrawSeparator();
            EditorGUILayout.LabelField("Naming Keywords", EditorStyles.boldLabel);

            var descStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                wordWrap  = true,
                richText  = true,
                normal    = { textColor = new Color(0.75f, 0.75f, 0.75f) },
            };
            var keyStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                fontStyle  = FontStyle.Bold,
                richText   = true,
                normal     = { textColor = new Color(0.55f, 0.85f, 1f) },
                fixedWidth = 64,
            };

            void Row(string keyword, string desc)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(8);
                GUILayout.Label(keyword, keyStyle);
                GUILayout.Label(desc, descStyle);
                EditorGUILayout.EndHorizontal();
            }

            Row("render",   "Trailing word. Exports the node as a PNG sprite and adds a uGUI Image component.");
            Row("9S",       "Trailing word. Same as \"render\" but sets Image type to Sliced. Border is auto-detected.");
            Row("button",   "Trailing word. Exports as a PNG sprite, adds Image + Button components.");
            Row("(auto)",   "No keyword needed for containers. Any Figma FRAME, GROUP, or COMPONENT is imported as a RectTransform layout node.");

            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField(
                "Example names:  \"PanelBG render\"   \"PopupBox 9S\"   \"DiveBtn button\"",
                EditorStyles.centeredGreyMiniLabel);
        }

        private static void DrawSeparator()
        {
            EditorGUILayout.Space(4);
            EditorGUI.DrawRect(
                EditorGUILayout.GetControlRect(false, 1),
                new Color(0.5f, 0.5f, 0.5f, 0.3f));
            EditorGUILayout.Space(4);
        }

        // ── Pipeline orchestration ─────────────────────────────

        private async void StartPipeline()
        {
            if (_isRunning) return;

            _scale        = FigmaImporterSettings.LoadScale();
            _outputFolder = FigmaImporterSettings.LoadOutputFolder();

            _log.Clear();
            _progress  = 0f;
            _isRunning = true;
            _cts       = new CancellationTokenSource();

            try
            {
                await RunPipelineAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                SetProgress(0f, "Cancelled.");
                Log("⏹ Import cancelled by user.", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                FailWith($"Unexpected error: {ex}");
            }
            finally
            {
                _isRunning = false;
                _cts?.Dispose();
                _cts = null;
                Repaint();
            }
        }

        private void CancelPipeline() => _cts?.Cancel();

        // ── Pipeline ───────────────────────────────────────────

        private async Task RunPipelineAsync(CancellationToken ct)
        {
            Log("═══ Figma Import pipeline started ═══", LogLevel.Info);

            string bridgeUrl   = FigmaImporterSettings.LoadBridgeUrl();
            string projectRoot = Path.GetDirectoryName(Application.dataPath);

            try
            {
                SetProgress(0.05f, "Starting bridge server…");
                Log("Step 1/5 — Ensuring bridge server is running…", LogLevel.Info);
                await FigmaBridgeProcess.EnsureRunningAsync(bridgeUrl, projectRoot, ct: ct);
                Log($"✓ Bridge ready at {bridgeUrl}", LogLevel.Success);

                await FigmaBridgeProcess.ResetAsync(bridgeUrl, CancellationToken.None);

                SetProgress(0.1f, "Sending export command to plugin…");
                Log("Step 2/5 — Sending command → Figma plugin will export automatically…", LogLevel.Info);
                await FigmaBridgeProcess.SendCommandAsync(bridgeUrl, _scale, _outputFolder, ct);
                Log("✓ Command sent. Waiting for plugin to export…", LogLevel.Success);

                SetProgress(0.15f, "Waiting for Figma plugin…");
                Log("Step 3/5 — Plugin exporting (keep Figma open)…", LogLevel.Info);
                await FigmaBridgeProcess.WaitUntilDoneAsync(
                    bridgeUrl,
                    onStatus: (msg, p) =>
                    {
                        SetProgress(Mathf.Lerp(0.15f, 0.75f, p), msg);
                        Log($"  {msg}", LogLevel.Info);
                        Repaint();
                    },
                    ct: ct);
                Log("✓ Plugin export complete.", LogLevel.Success);

                SetProgress(0.75f, "Applying import settings…");
                Log("Step 4/5 — Applying texture import settings…", LogLevel.Info);
                AssetDatabase.Refresh();

                var (manifest, rootBounds) = LocalManifestReader.Read(_outputFolder);
                Log($"✓ Manifest: {manifest.ById.Count} nodes, {manifest.TextureNodes.Count} textures.",
                    LogLevel.Success);

                FigmaTextureImporter.ApplyImportSettings(manifest, (p, msg) =>
                {
                    SetProgress(0.75f + p * 0.10f, msg);
                    Log($"  {msg}", LogLevel.Info);
                });

                SetProgress(0.88f, "Building uGUI hierarchy…");
                Log("Step 5/5 — Building uGUI hierarchy…", LogLevel.Info);

                string prefabsFolder = FigmaImporterSettings.LoadPrefabsFolder();
                FigmaHierarchyBuilder.Build(manifest, _targetCanvas, rootBounds, prefabsFolder);
                Log($"✓ Hierarchy built ({manifest.ById.Count} nodes).", LogLevel.Success);

                SetProgress(1f, "Import complete! ✓");
                Log("═══ Import complete! ═══", LogLevel.Success);

                EditorUtility.DisplayDialog(
                    "Figma Import Complete",
                    $"Imported {manifest.ById.Count} nodes via Figma plugin\n" +
                    $"({manifest.TextureNodes.Count} textures configured).",
                    "OK");
            }
            finally
            {
                await FigmaBridgeProcess.ResetAsync(bridgeUrl, CancellationToken.None);
            }
        }

        // ── Helpers ────────────────────────────────────────────

        private void SetProgress(float value, string message)
        {
            _progress      = Mathf.Clamp01(value);
            _statusMessage = message;
            Repaint();
        }

        private void FailWith(string error)
        {
            Log($"✗ ERROR: {error}", LogLevel.Error);
            SetProgress(0f, $"Failed: {error}");
            Debug.LogError($"[FigmaImporter] {error}");
        }

        private enum LogLevel { Info, Success, Warning, Error }

        private struct LogEntry
        {
            public string Text;
            public Color  Color;
        }

        private void Log(string text, LogLevel level)
        {
            Color color = level switch
            {
                LogLevel.Success => new Color(0.2f, 0.85f, 0.2f),
                LogLevel.Warning => new Color(1.0f, 0.80f, 0.2f),
                LogLevel.Error   => new Color(1.0f, 0.35f, 0.35f),
                _                => Color.white,
            };
            _log.Add(new LogEntry
            {
                Text  = $"[{DateTime.Now:HH:mm:ss}] {text}",
                Color = color,
            });
            _logScrollPos.y = float.MaxValue;
            Repaint();
        }
    }
}
