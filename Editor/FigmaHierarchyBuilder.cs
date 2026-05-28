// ============================================================
//  FigmaHierarchyBuilder.cs  —  Figma Unity Importer
//
//  Fourth pass of the pipeline.
//  Takes the fully populated NodeManifest and creates or updates
//  the actual Unity GameObject hierarchy under a root Canvas object.
//
//  Keyword → component wiring:
//    (auto FRAME/GROUP)  → RectTransform only (layout container)
//    "render"            → UnityEngine.UI.Image  (standard sprite)
//    "9S"               → UnityEngine.UI.Image  (Image.type = Sliced)
//    "button"           → UnityEngine.UI.Image  + Button
//
//  Coordinate system note:
//  Figma uses a top-left origin with Y increasing downward.
//  Unity's RectTransform uses a parent-relative anchor with Y increasing upward.
//  We pivot anchors at (0.5, 0.5) and convert positions accordingly.
// ============================================================

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace FigmaUnityImporter
{
    public static class FigmaHierarchyBuilder
    {
        public static void Build(
            NodeManifest manifest,
            Canvas       targetCanvas,
            FigmaRect    figmaRootBounds,
            string       prefabsFolder)
        {
            Undo.SetCurrentGroupName("Figma Import — Build Hierarchy");
            int undoGroup = Undo.GetCurrentGroup();

            Canvas canvas = targetCanvas ?? CreateNewCanvas();

            float parentCX = figmaRootBounds != null ? figmaRootBounds.X + figmaRootBounds.Width  * 0.5f : 0f;
            float parentCY = figmaRootBounds != null ? figmaRootBounds.Y + figmaRootBounds.Height * 0.5f : 0f;

            foreach (var rootNode in manifest.RootNodes)
            {
                Transform existing = canvas.transform.Find(rootNode.UnityName);
                GameObject rootGo;

                if (existing != null)
                {
                    rootGo = existing.gameObject;
                    Undo.RecordObject(rootGo, "Update " + rootNode.UnityName);
                    UpdateNode(rootNode, rootGo, parentCX, parentCY);
                }
                else
                {
                    rootGo = BuildNode(rootNode, canvas.transform, parentCX, parentCY);
                }

                if (!string.IsNullOrEmpty(prefabsFolder))
                {
                    if (!Directory.Exists(prefabsFolder))
                        Directory.CreateDirectory(prefabsFolder);

                    string prefabPath = $"{prefabsFolder}/{rootNode.UnityName}.prefab";
                    PrefabUtility.SaveAsPrefabAssetAndConnect(rootGo, prefabPath, InteractionMode.UserAction);
                }
            }

            Undo.CollapseUndoOperations(undoGroup);

            Debug.Log($"[FigmaImporter] Hierarchy built/updated: {manifest.ById.Count} nodes under '{canvas.name}'.");
        }

        // ── Node Builder (Create) ───────────────────────────────

        private static GameObject BuildNode(NodeInfo node, Transform parent, float parentCX, float parentCY)
        {
            GameObject go = CreateBaseObject(node.UnityName, parent);
            Undo.RegisterCreatedObjectUndo(go, "Create " + node.UnityName);

            ApplyBounds(go.GetComponent<RectTransform>(), node.Bounds, parentCX, parentCY);

            switch (node.Kind)
            {
                case NodeKind.Image:     WireImage(go, node, false); break;
                case NodeKind.NineSlice: WireImage(go, node, true);  break;
                case NodeKind.Button:    WireButton(go, node);       break;
                case NodeKind.Text:      WireText(go, node);         break;
            }

            float myCX = node.Bounds != null ? node.Bounds.X + node.Bounds.Width  * 0.5f : parentCX;
            float myCY = node.Bounds != null ? node.Bounds.Y + node.Bounds.Height * 0.5f : parentCY;

            foreach (var child in node.Children)
                BuildNode(child, go.transform, myCX, myCY);

            return go;
        }

        // ── Node Updater (Non-Destructive) ─────────────────────

        private static void UpdateNode(NodeInfo node, GameObject go, float parentCX, float parentCY)
        {
            Undo.RecordObject(go.transform, "Update Transform");

            if (go.name != node.UnityName)
            {
                Undo.RecordObject(go, "Rename back");
                go.name = node.UnityName;
            }
            if (!go.activeSelf)
            {
                Undo.RecordObject(go, "Activate");
                go.SetActive(true);
            }

            ApplyBounds(go.GetComponent<RectTransform>(), node.Bounds, parentCX, parentCY);

            switch (node.Kind)
            {
                case NodeKind.Image:     WireImage(go, node, false); break;
                case NodeKind.NineSlice: WireImage(go, node, true);  break;
                case NodeKind.Button:    WireButton(go, node);       break;
                case NodeKind.Text:      WireText(go, node);         break;
            }

            float myCX = node.Bounds != null ? node.Bounds.X + node.Bounds.Width  * 0.5f : parentCX;
            float myCY = node.Bounds != null ? node.Bounds.Y + node.Bounds.Height * 0.5f : parentCY;

            var existingChildren = new Dictionary<string, GameObject>();
            foreach (Transform child in go.transform)
            {
                string childName = child.name;
                if (childName.StartsWith("_DELETED_"))
                    childName = childName.Substring(9);
                if (!existingChildren.ContainsKey(childName))
                    existingChildren.Add(childName, child.gameObject);
            }

            foreach (var childNode in node.Children)
            {
                if (existingChildren.TryGetValue(childNode.UnityName, out GameObject existingChild))
                {
                    existingChildren.Remove(childNode.UnityName);
                    UpdateNode(childNode, existingChild, myCX, myCY);
                }
                else
                {
                    BuildNode(childNode, go.transform, myCX, myCY);
                }
            }

            foreach (var kvp in existingChildren)
            {
                GameObject leftover = kvp.Value;
                if (!leftover.name.StartsWith("_DELETED_"))
                {
                    Undo.RecordObject(leftover, "Mark Deleted");
                    leftover.name = "_DELETED_" + leftover.name;
                    leftover.SetActive(false);
                }
            }
        }

        // ── Component helpers ──────────────────────────────────

        private static GameObject CreateBaseObject(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.AddComponent<RectTransform>();
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void ApplyBounds(RectTransform rt, FigmaRect bounds, float parentCX, float parentCY)
        {
            if (bounds == null) return;

            Undo.RecordObject(rt, "Apply Bounds");

            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot     = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(bounds.Width, bounds.Height);

            float myCX = bounds.X + bounds.Width  * 0.5f;
            float myCY = bounds.Y + bounds.Height * 0.5f;

            rt.anchoredPosition = new Vector2(myCX - parentCX, -(myCY - parentCY));
        }

        private static void WireImage(GameObject go, NodeInfo node, bool sliced)
        {
            var img = go.GetComponent<Image>();
            if (img == null)
                img = Undo.AddComponent<Image>(go);
            else
                Undo.RecordObject(img, "Update Image");

            if (!string.IsNullOrEmpty(node.AssetPath))
            {
                var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(node.AssetPath);
                if (sprite != null)
                    img.sprite = sprite;
                else
                    Debug.LogWarning($"[FigmaImporter] Sprite not found at '{node.AssetPath}' for node '{node.FigmaName}'.");
            }

            img.type = sliced ? Image.Type.Sliced : Image.Type.Simple;
            if (!sliced) img.preserveAspect = true;
        }

        private static void WireButton(GameObject go, NodeInfo node)
        {
            WireImage(go, node, false);

            var btn = go.GetComponent<Button>();
            if (btn == null)
                btn = Undo.AddComponent<Button>(go);
            else
                Undo.RecordObject(btn, "Update Button");

            btn.targetGraphic = go.GetComponent<Image>();
        }

        private static void WireText(GameObject go, NodeInfo node)
        {
            if (node.TextData == null) return;
            var textData = node.TextData;

            var tmp = go.GetComponent<TMPro.TextMeshProUGUI>();
            if (tmp == null)
                tmp = Undo.AddComponent<TMPro.TextMeshProUGUI>(go);
            else
                Undo.RecordObject(tmp, "Update Text");

            tmp.text     = textData.Characters;
            tmp.fontSize = textData.FontSize;

            if (ColorUtility.TryParseHtmlString(textData.ColorHex, out Color c))
                tmp.color = c;

            TMPro.HorizontalAlignmentOptions hAlign = TMPro.HorizontalAlignmentOptions.Left;
            TMPro.VerticalAlignmentOptions   vAlign = TMPro.VerticalAlignmentOptions.Top;

            if (textData.AlignH == "CENTER")    hAlign = TMPro.HorizontalAlignmentOptions.Center;
            else if (textData.AlignH == "RIGHT") hAlign = TMPro.HorizontalAlignmentOptions.Right;
            else if (textData.AlignH == "JUSTIFIED") hAlign = TMPro.HorizontalAlignmentOptions.Justified;

            if (textData.AlignV == "CENTER")    vAlign = TMPro.VerticalAlignmentOptions.Middle;
            else if (textData.AlignV == "BOTTOM") vAlign = TMPro.VerticalAlignmentOptions.Bottom;

            tmp.alignment = (TMPro.TextAlignmentOptions)((int)hAlign | (int)vAlign);
        }

        // ── Canvas creation ────────────────────────────────────

        private static Canvas CreateNewCanvas()
        {
            var go = new GameObject("FigmaCanvas");
            Undo.RegisterCreatedObjectUndo(go, "Create FigmaCanvas");

            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            go.AddComponent<UnityEngine.UI.CanvasScaler>();
            go.AddComponent<UnityEngine.UI.GraphicRaycaster>();

            return canvas;
        }
    }
}
