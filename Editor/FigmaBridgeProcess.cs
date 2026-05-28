// ============================================================
//  FigmaBridgeProcess.cs  —  Figma Unity Importer
//
//  Manages the lifecycle of the Node.js bridge server process.
//  Unity starts it automatically when an import is triggered,
//  then drives the export via HTTP.
//
//  Responsibilities:
//    • Resolve  tools/figma-bridge/server.js from the package
//    • Start    the server if not already running
//    • Send     POST /command  with export settings
//    • Poll     GET  /status   until the plugin finishes
//    • Reset    POST /reset    after import completes
//    • Stop     the process when Unity domain reloads
// ============================================================

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;

namespace FigmaUnityImporter
{
    [InitializeOnLoad]
    public static class FigmaBridgeProcess
    {
        private static Process _process;

        static FigmaBridgeProcess()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting               += Stop;
        }

        // ── Package path resolution ─────────────────────────────

        /// <summary>
        /// Absolute path to the package root, resolved via PackageInfo.
        /// Works for git-installed, local-path, and embedded packages.
        /// </summary>
        public static string PackageRootPath
        {
            get
            {
                var assembly = typeof(FigmaBridgeProcess).Assembly;
                var info = PackageInfo.FindForAssembly(assembly);
                if (info != null)
                    return info.resolvedPath;

                // Fallback: assume embedded as Packages/figma-unity-importer
                return Path.GetFullPath("Packages/figma-unity-importer");
            }
        }

        public static string ServerScriptPath =>
            Path.Combine(PackageRootPath, "tools", "figma-bridge", "server.js");

        public static string PluginManifestPath =>
            Path.Combine(PackageRootPath, "tools", "figma-plugin", "manifest.json");

        // ── Lifecycle ───────────────────────────────────────────

        public static void Stop()
        {
            if (_process == null) return;

            bool alreadyExited = false;
            try   { alreadyExited = _process.HasExited; }
            catch { /* process handle may be invalid */ }

            if (!alreadyExited)
            {
                try
                {
                    _process.Kill();
                    Debug.Log("[FigmaImporter] Bridge server stopped.");
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[FigmaImporter] Could not stop bridge: {e.Message}");
                }
            }

            _process.Dispose();
            _process = null;
        }

        public static bool IsProcessRunning()
        {
            if (_process == null) return false;
            try { return !_process.HasExited; }
            catch { return false; }
        }

        public static async Task EnsureRunningAsync(
            string bridgeUrl,
            string projectRoot,
            int    startupTimeoutMs = 6000,
            CancellationToken ct    = default)
        {
            if (await PingAsync(bridgeUrl, ct)) return;

            string serverPath = ServerScriptPath;
            if (!File.Exists(serverPath))
                throw new FigmaApiException(
                    $"Bridge server not found at '{serverPath}'.\n" +
                    "Ensure the package is installed correctly.");

            Debug.Log($"[FigmaImporter] Starting bridge: node \"{serverPath}\"");

            var psi = new ProcessStartInfo
            {
                FileName               = "node",
                Arguments              = $"\"{serverPath}\" \"{projectRoot}\"",
                UseShellExecute        = false,
                CreateNoWindow         = true,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
            };

            _process = new Process { StartInfo = psi };
            _process.OutputDataReceived += (_, e) => { if (e.Data != null) Debug.Log($"[Bridge] {e.Data}"); };
            _process.ErrorDataReceived  += (_, e) => { if (e.Data != null) Debug.LogWarning($"[Bridge] {e.Data}"); };
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            var deadline = DateTime.UtcNow.AddMilliseconds(startupTimeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (await PingAsync(bridgeUrl, ct)) return;
                await Task.Delay(300, ct);
            }

            throw new FigmaApiException(
                $"Bridge server did not start within {startupTimeoutMs / 1000}s. " +
                "Is Node.js installed and in PATH?");
        }

        public static async Task SendCommandAsync(
            string bridgeUrl,
            float  scale,
            string outputFolder,
            CancellationToken ct = default)
        {
            var keywords = new[]
            {
                new { kw = FigmaNamingKeywords.KeywordButton.ToLowerInvariant(), kind = "Button"    },
                new { kw = FigmaNamingKeywords.Keyword9S.ToLowerInvariant(),     kind = "NineSlice" },
                new { kw = FigmaNamingKeywords.KeywordRender.ToLowerInvariant(), kind = "Image"     },
            };

            string payload = JsonConvert.SerializeObject(new { scale, outputFolder, keywords });
            using var req  = BuildPost($"{bridgeUrl}/command", payload);
            await req.SendAsync(ct);

            if (req.result != UnityWebRequest.Result.Success)
                throw new FigmaApiException($"Failed to send command to bridge: {req.error}");
        }

        public static async Task WaitUntilDoneAsync(
            string                bridgeUrl,
            Action<string, float> onStatus        = null,
            int                   timeoutMinutes  = 10,
            CancellationToken     ct              = default)
        {
            var deadline   = DateTime.UtcNow.AddMinutes(timeoutMinutes);
            int prevDone   = -1;
            int prevTotal  = -1;

            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                using var req = UnityWebRequest.Get($"{bridgeUrl}/status");
                await req.SendAsync(ct);

                if (req.result == UnityWebRequest.Result.Success)
                {
                    var data   = JObject.Parse(req.downloadHandler.text);
                    var status = data["status"]?.Value<string>() ?? "unknown";
                    var done   = data["imagesReceived"]?.Value<int>() ?? 0;
                    var total  = data["imagesTotal"]?.Value<int>()    ?? 0;

                    if (status == "done") return;

                    if (done != prevDone || total != prevTotal)
                    {
                        prevDone  = done;
                        prevTotal = total;

                        string msg;
                        float  progress;

                        if (status == "exporting" && total > 0)
                        {
                            int pct = (int)((float)done / total * 100);
                            msg      = $"Plugin exporting… {done}/{total} images ({pct}%)";
                            progress = (float)done / total;
                        }
                        else if (status == "exporting")
                        {
                            msg      = $"Plugin exporting… {done} images (counting…)";
                            progress = 0.1f;
                        }
                        else
                        {
                            msg      = "Waiting for Figma plugin…";
                            progress = 0f;
                        }

                        onStatus?.Invoke(msg, progress);
                    }
                }

                await Task.Delay(600, ct);
            }

            throw new FigmaApiException(
                $"Plugin export timed out after {timeoutMinutes} minutes. " +
                "Check that the Figma plugin is open and the bridge URL is correct.");
        }

        public static async Task ResetAsync(string bridgeUrl, CancellationToken ct = default)
        {
            try
            {
                using var req = BuildPost($"{bridgeUrl}/reset", "{}");
                await req.SendAsync(ct);
            }
            catch
            {
                // Best-effort reset — ignore failures
            }
        }

        // ── Helpers ────────────────────────────────────────────

        private static async Task<bool> PingAsync(string bridgeUrl, CancellationToken ct)
        {
            try
            {
                using var req = UnityWebRequest.Get($"{bridgeUrl}/status");
                req.timeout   = 2;
                await req.SendAsync(ct);
                return req.result == UnityWebRequest.Result.Success;
            }
            catch { return false; }
        }

        private static UnityWebRequest BuildPost(string url, string jsonBody)
        {
            var req = new UnityWebRequest(url, "POST")
            {
                uploadHandler   = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody)),
                downloadHandler = new DownloadHandlerBuffer(),
            };
            req.SetRequestHeader("Content-Type", "application/json");
            return req;
        }
    }

    public static class UnityWebRequestExtensions
    {
        public static Task SendAsync(this UnityWebRequest req, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<bool>();
            var op  = req.SendWebRequest();

            op.completed += _ =>
            {
                if (ct.IsCancellationRequested)
                    tcs.TrySetCanceled();
                else
                    tcs.TrySetResult(true);
            };

            ct.Register(() =>
            {
                req.Abort();
                tcs.TrySetCanceled();
            });

            return tcs.Task;
        }
    }
}
