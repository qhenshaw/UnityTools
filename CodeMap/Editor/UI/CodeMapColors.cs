using UnityEngine;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>Colours shared by the graph, matrix and lists. Mid-tones that read on both Editor skins.</summary>
    public static class CodeMapColors
    {
        private static readonly Color[] AssemblyPalette =
        {
            new Color32(0x4C, 0x9B, 0xE8, 0xFF), // blue
            new Color32(0x5D, 0xBB, 0x63, 0xFF), // green
            new Color32(0xB0, 0x7C, 0xE8, 0xFF), // purple
            new Color32(0xE8, 0xA2, 0x4C, 0xFF), // orange
            new Color32(0x3F, 0xBF, 0xB5, 0xFF), // teal
            new Color32(0xE8, 0x6F, 0xA8, 0xFF), // pink
        };

        public static readonly Color Error = new Color32(0xE5, 0x48, 0x4D, 0xFF);
        public static readonly Color Warning = new Color32(0xF0, 0xB2, 0x32, 0xFF);
        public static readonly Color Info = new Color32(0x6A, 0xA8, 0xE0, 0xFF);
        public static readonly Color Clean = new Color32(0x5D, 0xBB, 0x63, 0xFF);

        public static readonly Color Edge = new Color(0.6f, 0.6f, 0.6f, 0.45f);
        public static readonly Color EdgeDim = new Color(0.6f, 0.6f, 0.6f, 0.1f);
        public static readonly Color Outgoing = new Color32(0x4C, 0x9B, 0xE8, 0xFF);
        public static readonly Color Incoming = new Color32(0xE8, 0xA2, 0x4C, 0xFF);
        public static readonly Color Highlight = new Color32(0xFF, 0xD3, 0x4E, 0xFF);

        public static Color ForAssembly(int index) => AssemblyPalette[((index % AssemblyPalette.Length) + AssemblyPalette.Length) % AssemblyPalette.Length];

        public static Color ForSeverity(IssueSeverity? severity) => severity switch
        {
            IssueSeverity.Error => Error,
            IssueSeverity.Warning => Warning,
            IssueSeverity.Info => Info,
            _ => Clean,
        };

        public static Color ForKind(TypeKind kind) => kind switch
        {
            TypeKind.Interface => new Color32(0x3F, 0xBF, 0xB5, 0xFF),
            TypeKind.AbstractClass => new Color32(0x7F, 0xC6, 0xE8, 0xFF),
            TypeKind.MonoBehaviour => new Color32(0x4C, 0x9B, 0xE8, 0xFF),
            TypeKind.ScriptableObject => new Color32(0xB0, 0x7C, 0xE8, 0xFF),
            TypeKind.StaticClass => new Color32(0xE8, 0xA2, 0x4C, 0xFF),
            TypeKind.Struct or TypeKind.Enum => new Color32(0xA0, 0xA0, 0xA0, 0xFF),
            _ => new Color32(0x5D, 0xBB, 0x63, 0xFF),
        };

        /// <summary>Green (stable, 0) to red (unstable, 1).</summary>
        public static Color ForInstability(float instability) => Color.Lerp(Clean, Error, Mathf.Clamp01(instability));

        /// <summary>One- or two-letter glyph for a type kind, shown in the tree and on nodes.</summary>
        public static string Glyph(TypeKind kind) => kind switch
        {
            TypeKind.Interface => "I",
            TypeKind.AbstractClass => "A",
            TypeKind.StaticClass => "S",
            TypeKind.Struct => "St",
            TypeKind.Enum => "E",
            TypeKind.MonoBehaviour => "MB",
            TypeKind.ScriptableObject => "SO",
            _ => "C",
        };
    }
}
