// ============================================================
//  FigmaTextureImporter.cs  —  Figma Unity Importer
//
//  Applies import settings to PNGs that arrived from the plugin.
//  For each node in manifest.TextureNodes:
//    1. Apply TextureImporter settings (Sprite, Point filter, no mipmaps)
//    2. For _9S nodes: detect 9-slice borders via alpha-channel edge scan
// ============================================================

using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace FigmaUnityImporter
{
    public static class FigmaTextureImporter
    {
        public static void ApplyImportSettings(
            NodeManifest          manifest,
            Action<float, string> onProgress = null)
        {
            var nodes = manifest.TextureNodes;
            int total = nodes.Count;

            for (int i = 0; i < total; i++)
            {
                var node = nodes[i];
                if (!string.IsNullOrEmpty(node.AssetPath))
                {
                    onProgress?.Invoke((float)i / total, $"Settings: {node.UnityName}");
                    ApplyImportSettings(node);
                }
            }

            onProgress?.Invoke(1f, "Textures ready.");
        }

        private static void ApplyImportSettings(NodeInfo node)
        {
            var importer = AssetImporter.GetAtPath(node.AssetPath) as TextureImporter;
            if (importer == null)
            {
                Debug.LogWarning($"[FigmaImporter] No TextureImporter at '{node.AssetPath}'.");
                return;
            }

            bool dirty = false;

            if (importer.textureType         != TextureImporterType.Sprite)              { importer.textureType         = TextureImporterType.Sprite;              dirty = true; }
            if (importer.filterMode          != FilterMode.Point)                        { importer.filterMode          = FilterMode.Point;                        dirty = true; }
            if (importer.mipmapEnabled)                                                  { importer.mipmapEnabled       = false;                                   dirty = true; }
            if (importer.textureCompression  != TextureImporterCompression.Uncompressed) { importer.textureCompression  = TextureImporterCompression.Uncompressed; dirty = true; }
            if (!importer.sRGBTexture)                                                   { importer.sRGBTexture         = true;                                    dirty = true; }
            if (importer.spriteImportMode    != SpriteImportMode.Single)                 { importer.spriteImportMode    = SpriteImportMode.Single;                 dirty = true; }

            if (node.Kind == NodeKind.NineSlice)
            {
                Vector4 border = DetectBorder(node.AssetPath);
                if (importer.spriteBorder != border)
                {
                    importer.spriteBorder = border;
                    dirty = true;
                    Debug.Log($"[FigmaImporter] 9-slice border '{node.UnityName}': {border}");
                }
            }

            if (dirty)
            {
                importer.SaveAndReimport();
                Debug.Log($"[FigmaImporter] Settings applied → '{node.AssetPath}'");
            }
        }

        // ── 9-slice border detection ───────────────────────────

        private static Vector4 DetectBorder(string assetPath)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (tex == null) return new Vector4(8, 8, 8, 8);

            Texture2D readable = MakeReadable(tex);
            if (readable == null) return new Vector4(8, 8, 8, 8);

            int     w      = readable.width;
            int     h      = readable.height;
            Color[] pixels = readable.GetPixels();

            bool IsOpaque(int x, int y) => pixels[y * w + x].a > 0.5f;

            int left   = ScanForward(w / 2, x => { for (int y = 0; y < h; y++) if (IsOpaque(x, y)) return true; return false; });
            int right  = ScanForward(w / 2, x => { for (int y = 0; y < h; y++) if (IsOpaque(w - 1 - x, y)) return true; return false; });
            int bottom = ScanForward(h / 2, y => { for (int x = 0; x < w; x++) if (IsOpaque(x, y)) return true; return false; });
            int top    = ScanForward(h / 2, y => { for (int x = 0; x < w; x++) if (IsOpaque(x, h - 1 - y)) return true; return false; });

            if (readable != tex) UnityEngine.Object.DestroyImmediate(readable);

            return new Vector4(
                Mathf.Max(left,   4),
                Mathf.Max(bottom, 4),
                Mathf.Max(right,  4),
                Mathf.Max(top,    4));
        }

        private static int ScanForward(int limit, Func<int, bool> hasOpaque)
        {
            int border = 0;
            for (int i = 0; i < limit; i++)
            {
                if (hasOpaque(i)) border = i + 1;
                else break;
            }
            return border;
        }

        private static Texture2D MakeReadable(Texture2D source)
        {
            if (source == null)    return null;
            if (source.isReadable) return source;

            var rt = RenderTexture.GetTemporary(
                source.width, source.height, 0,
                RenderTextureFormat.Default, RenderTextureReadWrite.Linear);

            Graphics.Blit(source, rt);

            var prev = RenderTexture.active;
            RenderTexture.active = rt;

            var copy = new Texture2D(source.width, source.height);
            copy.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            copy.Apply();

            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return copy;
        }
    }
}
