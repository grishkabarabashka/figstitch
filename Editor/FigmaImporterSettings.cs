using UnityEditor;
using UnityEngine;

namespace FigmaUnityImporter
{
    public class FigmaImporterSettings : EditorWindow
    {
        // ── EditorPrefs keys ───────────────────────────────────

        internal const string PrefKeyScale        = "FigmaUnityImporter.Scale";
        internal const string PrefKeyOutputFolder = "FigmaUnityImporter.OutputFolder";
        internal const string PrefKeyPrefabsFolder= "FigmaUnityImporter.PrefabsFolder";
        internal const string PrefKeyBridgeUrl    = "FigmaUnityImporter.BridgeUrl";

        // ── Default values ─────────────────────────────────────

        private const float  DefaultScale        = 2f;
        internal const string DefaultOutputFolder = "Assets/_FigmaImport/Sprites";
        internal const string DefaultPrefabsFolder= "Assets/_FigmaImport/Prefabs";
        internal const string DefaultBridgeUrl   = "http://localhost:7788";

        // ── Window state ───────────────────────────────────────

        private string _bridgeUrl;
        private float  _scale;
        private string _outputFolder;
        private string _prefabsOutputFolder;

        private Vector2 _scrollPos;

        // ── Window Opening ───────────────────────────────────────

        public static void OpenSettings()
        {
            var window = GetWindow<FigmaImporterSettings>(
                utility: true,
                title: "Figma Importer — Settings",
                focus: true);

            window.minSize = new Vector2(440, 380);
            window.maxSize = new Vector2(720, 560);
            window.Show();
        }

        // ── Lifecycle ──────────────────────────────────────────

        private void OnEnable()  => LoadPrefs();
        private void OnDisable() => SavePrefs();

        // ── GUI ────────────────────────────────────────────────

        private void OnGUI()
        {
            DrawHeader();

            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);
            DrawBridgeSection();
            EditorGUILayout.Space(8);
            DrawExportSection();
            EditorGUILayout.Space(8);
            DrawPluginPathSection();
            EditorGUILayout.Space(8);
            DrawButtonRow();
            EditorGUILayout.EndScrollView();
        }

        // ── GUI helpers ────────────────────────────────────────

        private void DrawHeader()
        {
            EditorGUILayout.Space(6);
            var headerStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize  = 14,
                alignment = TextAnchor.MiddleCenter,
            };
            EditorGUILayout.LabelField("⚙  Figma Unity Importer — Settings", headerStyle, GUILayout.Height(26));
            EditorGUILayout.LabelField(
                "Configure credentials and export options. Token is stored in EditorPrefs (OS-local only).",
                EditorStyles.wordWrappedMiniLabel);
            DrawSeparator();
        }

        private void DrawBridgeSection()
        {
            EditorGUILayout.LabelField("Plugin Bridge", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Start the bridge:  node <package>/tools/figma-bridge/server.js .\n" +
                "Then run the Figma plugin inside Figma and click Export.",
                MessageType.Info);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(new GUIContent("Bridge URL"), GUILayout.Width(100));
            _bridgeUrl = EditorGUILayout.TextField(_bridgeUrl ?? DefaultBridgeUrl);
            EditorGUILayout.EndHorizontal();
        }

        private void DrawExportSection()
        {
            DrawSeparator();
            EditorGUILayout.LabelField("Export Options", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                new GUIContent("Export Scale",
                    "PNG render scale passed to the Figma Images API.\n" +
                    "2× is recommended for retina / high-DPI UI sprites."),
                GUILayout.Width(100));
            _scale = EditorGUILayout.Slider(_scale, 0.5f, 4f);
            EditorGUILayout.LabelField($"({_scale:F1}×)", GUILayout.Width(42));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                new GUIContent("Sprites Folder",
                    "Project-relative path where downloaded PNGs are saved.\n" +
                    "Example: Assets/_FigmaImport/Sprites"),
                GUILayout.Width(100));
            _outputFolder = EditorGUILayout.TextField(_outputFolder ?? DefaultOutputFolder);
            if (GUILayout.Button("Browse…", GUILayout.Width(70)))
                BrowseFolder(ref _outputFolder, "Sprites");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                new GUIContent("Prefabs Folder",
                    "Project-relative path where generated UI Prefabs are saved.\n" +
                    "Example: Assets/_FigmaImport/Prefabs"),
                GUILayout.Width(100));
            _prefabsOutputFolder = EditorGUILayout.TextField(_prefabsOutputFolder ?? DefaultPrefabsFolder);
            if (GUILayout.Button("Browse…", GUILayout.Width(70)))
                BrowseFolder(ref _prefabsOutputFolder, "Prefabs");
            EditorGUILayout.EndHorizontal();

            if (!(_outputFolder ?? "").StartsWith("Assets/"))
                EditorGUILayout.HelpBox(
                    "Output folder must be inside the Assets/ directory.",
                    MessageType.Error);
        }

        private void DrawPluginPathSection()
        {
            DrawSeparator();
            EditorGUILayout.LabelField("Figma Plugin", EditorStyles.boldLabel);
            string pluginPath = FigmaBridgeProcess.PluginManifestPath;
            EditorGUILayout.HelpBox(
                $"Install the plugin in Figma via  Plugins › Development › Import plugin from manifest:\n{pluginPath}",
                MessageType.Info);
        }

        private void DrawButtonRow()
        {
            DrawSeparator();
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Reset to Defaults", GUILayout.Width(140)))
                ResetToDefaults();

            if (GUILayout.Button("Save", GUILayout.Width(100)))
            {
                SavePrefs();
                ShowNotification(new GUIContent("✓ Settings saved"));
            }

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4);
        }

        private static void DrawSeparator()
        {
            EditorGUILayout.Space(4);
            var rect = EditorGUILayout.GetControlRect(false, 1);
            EditorGUI.DrawRect(rect, new Color(0.5f, 0.5f, 0.5f, 0.3f));
            EditorGUILayout.Space(4);
        }

        // ── Prefs helpers ──────────────────────────────────────

        private void LoadPrefs()
        {
            _bridgeUrl           = EditorPrefs.GetString(PrefKeyBridgeUrl,    DefaultBridgeUrl);
            _scale               = EditorPrefs.GetFloat (PrefKeyScale,        DefaultScale);
            _outputFolder        = EditorPrefs.GetString(PrefKeyOutputFolder, DefaultOutputFolder);
            _prefabsOutputFolder = EditorPrefs.GetString(PrefKeyPrefabsFolder,DefaultPrefabsFolder);
        }

        private void SavePrefs()
        {
            EditorPrefs.SetString(PrefKeyBridgeUrl,    _bridgeUrl           ?? DefaultBridgeUrl);
            EditorPrefs.SetFloat (PrefKeyScale,        _scale);
            EditorPrefs.SetString(PrefKeyOutputFolder, _outputFolder        ?? DefaultOutputFolder);
            EditorPrefs.SetString(PrefKeyPrefabsFolder,_prefabsOutputFolder ?? DefaultPrefabsFolder);
        }

        private void ResetToDefaults()
        {
            _scale               = DefaultScale;
            _outputFolder        = DefaultOutputFolder;
            _prefabsOutputFolder = DefaultPrefabsFolder;
        }

        // ── Internal accessors ──────────────────────────────────

        internal static string  LoadBridgeUrl()    => EditorPrefs.GetString(PrefKeyBridgeUrl,    DefaultBridgeUrl);
        internal static float   LoadScale()        => EditorPrefs.GetFloat (PrefKeyScale,        DefaultScale);
        internal static string  LoadOutputFolder() => EditorPrefs.GetString(PrefKeyOutputFolder, DefaultOutputFolder);
        internal static string  LoadPrefabsFolder()=> EditorPrefs.GetString(PrefKeyPrefabsFolder,DefaultPrefabsFolder);

        // ── Folder browser ────────────────────────────────────

        private void BrowseFolder(ref string pathField, string defaultName)
        {
            string selected = EditorUtility.OpenFolderPanel(
                $"Select {defaultName} Folder",
                Application.dataPath,
                defaultName);

            if (string.IsNullOrEmpty(selected)) return;

            string dataPath = Application.dataPath;
            if (selected.StartsWith(dataPath))
            {
                pathField = "Assets" + selected.Substring(dataPath.Length)
                                               .Replace('\\', '/');
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "Invalid Folder",
                    "Please select a folder inside the project's Assets directory.",
                    "OK");
            }
        }
    }
}
