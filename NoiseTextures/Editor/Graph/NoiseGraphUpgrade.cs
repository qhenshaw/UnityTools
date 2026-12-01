using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Upgrades noise graphs made before the noise texture editor moved into Unity Tools. A .noisegraph file stores
    /// the namespace and assembly of every node and setting it uses, and both changed with the move
    /// (<c>NoiseTextures</c> in <c>NoiseTextureEditor.Editor</c> became <c>UnityTools.NoiseTextures</c>), so an older
    /// graph doesn't load until those names are rewritten. On every script reload the project's graphs are checked,
    /// and a warning names the menu command that rewrites them.
    /// </summary>
    [InitializeOnLoad]
    internal static class NoiseGraphUpgrade
    {
        const string MenuPath = "Tools/UnityTools/Upgrade Noise Graphs";
        const string OldAssembly = "NoiseTextureEditor.Editor";
        const string NewName = "UnityTools.NoiseTextures";

        static readonly Regex OldAssemblyName = new Regex(@"\bNoiseTextureEditor\.Editor\b");
        // "NoiseTextures" as a namespace: followed by a dot (a type or a sub-namespace) or at the end of "ns: ...",
        // and not already preceded by "UnityTools.".
        static readonly Regex OldNamespace = new Regex(@"(?<!UnityTools\.)\bNoiseTextures\b(?=\.|,|\s*\}|\s*$)", RegexOptions.Multiline);

        static NoiseGraphUpgrade() => EditorApplication.delayCall += WarnAboutOldGraphs;

        static void WarnAboutOldGraphs()
        {
            List<string> old = FindOldGraphs();
            if (old.Count == 0) return;
            Debug.LogWarning($"{old.Count} noise graph(s) were made before the noise texture editor moved into Unity Tools " +
                             $"and won't load until they're upgraded: {string.Join(", ", old)}. Choose {MenuPath.Replace("/", " > ")} to upgrade them.");
        }

        /// <summary>The project's .noisegraph files (under Assets) that still use the old names.</summary>
        internal static List<string> FindOldGraphs()
        {
            var old = new List<string>();
            if (!Directory.Exists("Assets")) return old;
            foreach (string file in Directory.EnumerateFiles("Assets", "*." + NoiseGraph.AssetExtension, SearchOption.AllDirectories))
            {
                try
                {
                    if (NeedsUpgrade(File.ReadAllText(file))) old.Add(file.Replace('\\', '/'));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return old;
        }

        internal static bool NeedsUpgrade(string text) => text.Contains(OldAssembly) || OldNamespace.IsMatch(text);

        /// <summary>The graph file's text with the old namespace and assembly names replaced by the new ones.</summary>
        internal static string Upgrade(string text)
        {
            text = OldAssemblyName.Replace(text, NewName);
            return OldNamespace.Replace(text, NewName);
        }

        [MenuItem(MenuPath)]
        static void UpgradeAll()
        {
            List<string> old = FindOldGraphs();
            if (old.Count == 0)
            {
                Debug.Log("Every noise graph in the project is up to date.");
                return;
            }
            if (!EditorUtility.DisplayDialog("Upgrade Noise Graphs",
                    $"Rewrite {old.Count} noise graph file(s) to use the Unity Tools names?\n\n{string.Join("\n", old)}\n\n" +
                    "This edits the files directly and can't be undone, so commit or back them up first.", "Upgrade", "Cancel"))
                return;

            foreach (string path in old)
                File.WriteAllText(path, Upgrade(File.ReadAllText(path)));
            foreach (string path in old)
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            Debug.Log($"Upgraded {old.Count} noise graph(s): {string.Join(", ", old)}.");
        }
    }
}
