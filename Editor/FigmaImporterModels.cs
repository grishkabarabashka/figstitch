using System;
using System.Collections.Generic;
using UnityEngine;

namespace FigmaUnityImporter
{
    public class FigmaApiException : Exception
    {
        public FigmaApiException(string message) : base(message) { }
        public FigmaApiException(string message, Exception inner) : base(message, inner) { }
    }

    public static class FigmaNamingKeywords
    {
        public const string KeywordRender = "render";
        public const string Keyword9S = "9S";
        public const string KeywordButton = "button";
    }

    public class FigmaRect
    {
        public float X      { get; set; }
        public float Y      { get; set; }
        public float Width  { get; set; }
        public float Height { get; set; }
    }

    public enum NodeKind
    {
        Ignored,
        Layout,
        Image,
        NineSlice,
        Button,
        Text,
    }

    public class NodeInfo
    {
        public string FigmaId { get; set; }
        public string FigmaName { get; set; }
        public string UnityName { get; set; }
        public NodeKind Kind { get; set; }
        public FigmaRect Bounds { get; set; }
        public List<NodeInfo> Children { get; } = new List<NodeInfo>();

        public bool NeedsTexture =>
            Kind == NodeKind.Image ||
            Kind == NodeKind.NineSlice ||
            Kind == NodeKind.Button;

        public string ImageUrl { get; set; }
        public string AssetPath { get; set; }
        public FigmaTextData TextData { get; set; }
    }

    public class FigmaTextData
    {
        public string Characters { get; set; }
        public float  FontSize   { get; set; }
        public string ColorHex   { get; set; }
        public string AlignH     { get; set; }
        public string AlignV     { get; set; }
    }

    public class NodeManifest
    {
        public List<NodeInfo> RootNodes { get; } = new List<NodeInfo>();
        public Dictionary<string, NodeInfo> ById { get; } = new Dictionary<string, NodeInfo>();
        public List<NodeInfo> TextureNodes { get; } = new List<NodeInfo>();

        internal void Register(NodeInfo info)
        {
            if (ById.ContainsKey(info.FigmaId))
            {
                Debug.LogWarning(
                    $"[FigmaImporter] Duplicate node id '{info.FigmaId}' ({info.FigmaName}). " +
                    "Second occurrence ignored.");
                return;
            }

            ById[info.FigmaId] = info;

            if (info.NeedsTexture)
                TextureNodes.Add(info);
        }
    }
}
