using System;
using System.Collections.Generic;
using System.IO;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Starting points for new noise graphs. A template is an ordinary .noisegraph carrying the
    /// <see cref="Label"/> asset label, so it can live in any folder and is found wherever it is. A new graph made from
    /// one is a copy of its file, with the label taken off. The ones that ship with the editor are in
    /// <see cref="BuiltInFolder"/>; <see cref="SaveAsTemplate"/> copies a graph into <see cref="UserFolder"/>.
    /// </summary>
    internal static class NoiseGraphTemplates
    {
        /// <summary>The asset label that makes a noise graph a template.</summary>
        public const string Label = "NoiseGraphTemplate";
        public const string BuiltInFolder = "Packages/com.qhenshaw.unitytools/NoiseTextures/Templates";
        /// <summary>Where Save As Template puts its copies.</summary>
        public const string UserFolder = "Assets/NoiseGraphTemplates";

        const string SaveMenu = "Assets/Noise Graph/Save As Template";
        const string RemoveMenu = "Assets/Noise Graph/Remove From Templates";

        /// <summary>One template, as the picker lists it.</summary>
        internal readonly struct Template
        {
            public readonly string Path;
            public Template(string path) => Path = path;
            public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
            public bool IsBuiltIn => Path.StartsWith(BuiltInFolder + "/", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Every template in the project: the built-in ones first, then the rest, each by name.</summary>
        public static List<Template> All()
        {
            var templates = new List<Template>();
            foreach (string guid in AssetDatabase.FindAssets("l:" + Label))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (NoiseGraphBaker.IsGraphPath(path)) templates.Add(new Template(path));
            }
            templates.Sort((a, b) => a.IsBuiltIn != b.IsBuiltIn
                ? (a.IsBuiltIn ? -1 : 1)
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return templates;
        }

        public static bool IsTemplate(string path)
        {
            if (!NoiseGraphBaker.IsGraphPath(path)) return false;
            UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            return asset != null && Array.IndexOf(AssetDatabase.GetLabels(asset), Label) >= 0;
        }

        /// <summary>The template whose path or name (case ignored) is <paramref name="pathOrName"/>, or null.</summary>
        public static string Find(string pathOrName)
        {
            if (string.IsNullOrWhiteSpace(pathOrName)) return null;
            string wanted = pathOrName.Trim().Replace('\\', '/');
            foreach (Template template in All())
                if (string.Equals(template.Path, wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(template.Name, wanted, StringComparison.OrdinalIgnoreCase))
                    return template.Path;
            return null;
        }

        /// <summary>
        /// A new graph at <paramref name="path"/>: a copy of the template at <paramref name="templatePath"/>, or an
        /// empty graph when it's null or empty. Null when the copy fails.
        /// </summary>
        public static NoiseGraph Create(string path, string templatePath)
        {
            if (string.IsNullOrEmpty(templatePath)) return NoiseGraphAuthoring.Create(path);
            if (AssetDatabase.LoadMainAssetAtPath(path) != null) AssetDatabase.DeleteAsset(path);
            if (!AssetDatabase.CopyAsset(templatePath, path)) return null;
            SetLabel(path, false);
            return GraphDatabase.LoadGraph<NoiseGraph>(path);
        }

        /// <summary>
        /// Copies the graph at <paramref name="graphPath"/> into <see cref="UserFolder"/> as a template, under a name
        /// no other file there has. Returns the copy's path, or null when it couldn't be made.
        /// </summary>
        public static string SaveAsTemplate(string graphPath, string name = null)
        {
            if (!NoiseGraphBaker.IsGraphPath(graphPath) || !File.Exists(FileUtil.GetPhysicalPath(graphPath))) return null;
            if (!AssetDatabase.IsValidFolder(UserFolder))
                AssetDatabase.CreateFolder(Path.GetDirectoryName(UserFolder).Replace('\\', '/'), Path.GetFileName(UserFolder));
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(graphPath);
            string path = AssetDatabase.GenerateUniqueAssetPath($"{UserFolder}/{name.Trim()}.{NoiseGraph.AssetExtension}");

            // Save first, so the template has the edits still open in the graph window.
            NoiseGraph open = GraphDatabase.LoadGraph<NoiseGraph>(graphPath);
            if (open != null) GraphDatabase.SaveGraph(open);
            if (!AssetDatabase.CopyAsset(graphPath, path)) return null;
            SetLabel(path, true);
            return path;
        }

        /// <summary>Adds or removes the template label. The file stays where it is either way.</summary>
        public static void SetLabel(string path, bool template)
        {
            UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset == null) return;
            var labels = new List<string>(AssetDatabase.GetLabels(asset));
            bool has = labels.Contains(Label);
            if (has == template) return;
            if (template) labels.Add(Label);
            else labels.Remove(Label);
            AssetDatabase.SetLabels(asset, labels.ToArray());
        }

        // ---- Project window menu ----

        static string Selected() => Selection.activeObject ? AssetDatabase.GetAssetPath(Selection.activeObject) : null;

        [MenuItem(SaveMenu, true)]
        static bool CanSaveSelected() => NoiseGraphBaker.IsGraphPath(Selected());

        [MenuItem(SaveMenu, false, 2001)]
        static void SaveSelected()
        {
            string path = SaveAsTemplate(Selected());
            if (path == null)
            {
                Debug.LogError($"Couldn't save {Selected()} as a noise graph template.");
                return;
            }
            Debug.Log($"Saved a noise graph template to {path}. It's offered whenever a new noise graph is created.");
            EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
        }

        [MenuItem(RemoveMenu, true)]
        static bool CanRemoveSelected() => IsTemplate(Selected()) && !new Template(Selected()).IsBuiltIn;

        [MenuItem(RemoveMenu, false, 2002)]
        static void RemoveSelected() => SetLabel(Selected(), false);
    }
}
