// ============================================================
//  FigmaHierarchyExporter.cs  —  Figma Unity Importer
//
//  Reverse Sync: Exports a selected Unity RectTransform back to Figma.
//  Right-click a GameObject in the Hierarchy → Figma Importer / Export to Figma
// ============================================================

using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEngine.Networking;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FigmaUnityImporter
{
    public class FigmaExportNode
    {
        public string Name;
        public string Type; // "Frame", "Rectangle", "Text"
        public float X;
        public float Y;
        public float Width;
        public float Height;
        public string ColorHex;

        public string Characters;
        public float FontSize;
        public string AlignH;
        public string AlignV;

        public List<FigmaExportNode> Children = new List<FigmaExportNode>();
    }

    public static class FigmaHierarchyExporter
    {
        [MenuItem("GameObject/Figma Importer/Export to Figma", false, 10)]
        private static void ExportSelectedToFigma(MenuCommand menuCommand)
        {
            var go = menuCommand.context as GameObject;
            if (go == null) return;

            if (!EditorUtility.DisplayDialog("Export to Figma",
                $"This will export '{go.name}' to the currently open Figma document.\n" +
                "Make sure the Figma Unity Bridge is running and the Figma plugin is open.",
                "Export", "Cancel"))
                return;

            RunExportAsync(go.transform).WrapErrors();
        }

        private static async Task RunExportAsync(Transform root)
        {
            string bridgeUrl = FigmaImporterSettings.LoadBridgeUrl();

            try
            {
                EditorUtility.DisplayProgressBar("Exporting to Figma", "Parsing hierarchy...", 0.2f);
                var rootNode = ParseNode(root, true);

                EditorUtility.DisplayProgressBar("Exporting to Figma", "Sending to bridge...", 0.6f);
                string json = JsonConvert.SerializeObject(new ExportPayload { commandToFigma = rootNode });

                using var req = new UnityWebRequest($"{bridgeUrl}/command-to-figma", "POST");
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                req.uploadHandler   = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");

                await req.SendAsync();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogError($"[FigmaExporter] Bridge error: {req.error}");
                    EditorUtility.DisplayDialog("Export Failed", $"Bridge error: {req.error}\nIs the bridge running?", "OK");
                }
                else
                {
                    Debug.Log("[FigmaExporter] Successfully sent export command to Figma plugin.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[FigmaExporter] Exception: {ex}");
                EditorUtility.DisplayDialog("Export Failed", "An unexpected error occurred. See console.", "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static FigmaExportNode ParseNode(Transform t, bool isRoot)
        {
            var node = new FigmaExportNode { Name = t.name, Type = "Frame" };

            var rt = t as RectTransform;
            if (rt != null)
            {
                node.Width  = rt.rect.width  * rt.lossyScale.x / (rt.parent != null ? rt.parent.lossyScale.x : 1f);
                node.Height = rt.rect.height * rt.lossyScale.y / (rt.parent != null ? rt.parent.lossyScale.y : 1f);

                if (isRoot)
                {
                    node.Width = rt.rect.width;
                    node.Height = rt.rect.height;
                    node.X = 0;
                    node.Y = 0;
                }
                else
                {
                    var parentRT = rt.parent as RectTransform;
                    if (parentRT != null)
                    {
                        Vector2 parentTopLeft  = new Vector2(parentRT.rect.xMin, parentRT.rect.yMax);
                        Vector2 childPivotOffset = new Vector2(rt.rect.xMin * rt.localScale.x, rt.rect.yMax * rt.localScale.y);
                        Vector2 childTopLeft   = (Vector2)rt.localPosition + childPivotOffset;

                        node.X = childTopLeft.x - parentTopLeft.x;
                        node.Y = parentTopLeft.y - childTopLeft.y;
                    }
                    else
                    {
                        node.X = t.localPosition.x;
                        node.Y = -t.localPosition.y;
                    }
                }
            }
            else
            {
                node.Width  = 100;
                node.Height = 100;
                node.X = isRoot ? 0 : t.localPosition.x;
                node.Y = isRoot ? 0 : -t.localPosition.y;
            }

            var tmp = t.GetComponent<TextMeshProUGUI>();
            var img = t.GetComponent<Image>();

            if (tmp != null)
            {
                node.Type       = "Text";
                node.Characters = tmp.text;
                node.FontSize   = tmp.fontSize;
                node.ColorHex   = ColorUtility.ToHtmlStringRGBA(tmp.color);

                node.AlignH = "LEFT";
                if (tmp.horizontalAlignment == HorizontalAlignmentOptions.Center) node.AlignH = "CENTER";
                else if (tmp.horizontalAlignment == HorizontalAlignmentOptions.Right) node.AlignH = "RIGHT";

                node.AlignV = "TOP";
                if (tmp.verticalAlignment == VerticalAlignmentOptions.Middle) node.AlignV = "CENTER";
                else if (tmp.verticalAlignment == VerticalAlignmentOptions.Bottom) node.AlignV = "BOTTOM";
            }
            else if (img != null)
            {
                node.Type     = "Frame";
                node.ColorHex = ColorUtility.ToHtmlStringRGBA(img.color);
            }

            foreach (Transform child in t)
            {
                if (child.name.StartsWith("_DELETED_") || !child.gameObject.activeSelf)
                    continue;
                node.Children.Add(ParseNode(child, false));
            }

            return node;
        }

        [Serializable]
        private class ExportPayload
        {
            public FigmaExportNode commandToFigma;
        }
    }

    public static class TaskExtensions
    {
        public static async void WrapErrors(this Task task)
        {
            try { await task; }
            catch (Exception ex) { Debug.LogException(ex); }
        }
    }
}
