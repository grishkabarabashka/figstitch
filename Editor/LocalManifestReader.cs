// ============================================================
//  LocalManifestReader.cs  —  Figma Unity Importer
//
//  Reads the manifest.json produced by the Figma plugin bridge
//  and reconstructs a NodeManifest + FigmaRect rootBounds.
//
//  Expected file location:
//    <outputFolder>/manifest.json
//  e.g.  Assets/_FigmaImport/Sprites/manifest.json
// ============================================================

using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FigmaUnityImporter
{
    public static class LocalManifestReader
    {
        public static (NodeManifest manifest, FigmaRect rootBounds) Read(string outputFolder)
        {
            string absPath = AbsoluteManifestPath(outputFolder);

            if (!File.Exists(absPath))
                throw new FigmaApiException(
                    $"manifest.json not found at '{absPath}'.\n" +
                    "Run the Figma plugin export first, then retry.");

            string  json = File.ReadAllText(absPath);
            JObject root = JObject.Parse(json);

            var rootBounds = ParseRect(root["rootBounds"]);

            var entries = root["nodes"]?.ToObject<List<NodeEntry>>()
                          ?? new List<NodeEntry>();

            var infoById = new Dictionary<string, NodeInfo>(entries.Count);
            var manifest = new NodeManifest();

            foreach (var e in entries)
            {
                var info = new NodeInfo
                {
                    FigmaId   = e.Id,
                    FigmaName = e.FigmaName,
                    UnityName = e.UnityName,
                    Kind      = ParseKind(e.Kind),
                    Bounds    = e.Bounds,
                    AssetPath = e.AssetPath,
                    TextData  = e.TextData != null ? new FigmaTextData
                    {
                        Characters = e.TextData["characters"]?.ToString() ?? "",
                        FontSize   = e.TextData["fontSize"]?.Value<float>() ?? 14f,
                        ColorHex   = e.TextData["colorHex"]?.ToString() ?? "#FFFFFFFF",
                        AlignH     = e.TextData["alignH"]?.ToString() ?? "LEFT",
                        AlignV     = e.TextData["alignV"]?.ToString() ?? "TOP",
                    } : null,
                };

                infoById[e.Id] = info;
                manifest.Register(info);
            }

            foreach (var e in entries)
            {
                if (!infoById.TryGetValue(e.Id, out var info)) continue;

                if (!string.IsNullOrEmpty(e.ParentId)
                    && infoById.TryGetValue(e.ParentId, out var parent))
                    parent.Children.Add(info);
                else
                    manifest.RootNodes.Add(info);
            }

            Debug.Log(
                $"[FigmaImporter] Local manifest loaded: {entries.Count} nodes " +
                $"({manifest.TextureNodes.Count} textures).");

            return (manifest, rootBounds);
        }

        public static string AbsoluteManifestPath(string outputFolder)
        {
            string relative = outputFolder
                .Replace("Assets/", "")
                .Replace('/', Path.DirectorySeparatorChar);

            return Path.Combine(Application.dataPath, relative, "manifest.json");
        }

        private static NodeKind ParseKind(string kind) => kind switch
        {
            "Image"     => NodeKind.Image,
            "NineSlice" => NodeKind.NineSlice,
            "Button"    => NodeKind.Button,
            "Text"      => NodeKind.Text,
            _           => NodeKind.Layout,
        };

        private static FigmaRect ParseRect(JToken token)
        {
            if (token == null) return null;
            return new FigmaRect
            {
                X      = token["x"]?.Value<float>()      ?? 0f,
                Y      = token["y"]?.Value<float>()      ?? 0f,
                Width  = token["width"]?.Value<float>()  ?? 1920f,
                Height = token["height"]?.Value<float>() ?? 1080f,
            };
        }

        private class NodeEntry
        {
            [JsonProperty("id")]        public string    Id        { get; set; }
            [JsonProperty("figmaName")] public string    FigmaName { get; set; }
            [JsonProperty("unityName")] public string    UnityName { get; set; }
            [JsonProperty("kind")]      public string    Kind      { get; set; }
            [JsonProperty("parentId")]  public string    ParentId  { get; set; }
            [JsonProperty("assetPath")] public string    AssetPath { get; set; }
            [JsonProperty("bounds")]    public FigmaRect Bounds    { get; set; }
            [JsonProperty("textData")]  public JObject   TextData  { get; set; }
        }
    }
}
