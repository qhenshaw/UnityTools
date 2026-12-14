using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Formats.Fbx.Exporter;
using UnityEngine;

namespace UnityTools.TerrainExporter.Editor
{
    // Tools > UnityTools > Terrain FBX Exporter: exports each selected Terrain as its own FBX (<Terrain name>.fbx in the output
    // folder, overwriting), as a reference mesh for artists. Settings persist in EditorPrefs.
    public class TerrainExporterWindow : EditorWindow
    {
        enum Density
        {
            [InspectorName("Full")] Full = 1,
            [InspectorName("1/2")] Half = 2,
            [InspectorName("1/4")] Quarter = 4,
            [InspectorName("1/8")] Eighth = 8,
        }

        const string PrefPrefix = "TerrainExporter.";
        string PrefKey(string name) => PrefPrefix + PlayerSettings.productGUID + "." + name;

        Density density = Density.Full;
        TerrainPivot pivot = TerrainPivot.TerrainCorner;
        string outputFolder;
        Vector2 scroll;

        [MenuItem("Tools/UnityTools/Terrain FBX Exporter")]
        static void Open() => GetWindow<TerrainExporterWindow>("Terrain FBX Exporter");

        void OnEnable()
        {
            density = (Density)EditorPrefs.GetInt(PrefKey("Density"), (int)Density.Full);
            pivot = (TerrainPivot)EditorPrefs.GetInt(PrefKey("Pivot"), (int)TerrainPivot.TerrainCorner);
            outputFolder = EditorPrefs.GetString(PrefKey("OutputFolder"),
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "TerrainExports")));
        }

        void SavePrefs()
        {
            EditorPrefs.SetInt(PrefKey("Density"), (int)density);
            EditorPrefs.SetInt(PrefKey("Pivot"), (int)pivot);
            EditorPrefs.SetString(PrefKey("OutputFolder"), outputFolder);
        }

        void OnSelectionChange() => Repaint();

        static List<Terrain> SelectedTerrains() =>
            Selection.gameObjects
                .Select(go => go.GetComponent<Terrain>())
                .Where(t => t != null && t.terrainData != null)
                .Distinct()
                .ToList();

        void OnGUI()
        {
            EditorGUI.BeginChangeCheck();

            EditorGUILayout.LabelField("Settings", EditorStyles.boldLabel);
            density = (Density)EditorGUILayout.EnumPopup(
                new GUIContent("Density", "Take every Nth heightmap sample. The terrain's far edges are always included."), density);
            pivot = (TerrainPivot)EditorGUILayout.EnumPopup(new GUIContent("Pivot",
                "Terrain Corner: pivot at the terrain's corner, placed at its scene position.\n" +
                "World Origin: pivot at the world origin, vertices in world space.\n" +
                "Center (Base Height): pivot at the terrain's center at its base, placed at the origin."), pivot);

            using (new EditorGUILayout.HorizontalScope())
            {
                outputFolder = EditorGUILayout.TextField("Output Folder", outputFolder);
                if (GUILayout.Button("...", GUILayout.Width(28)))
                {
                    string picked = EditorUtility.OpenFolderPanel("Terrain FBX Output Folder", outputFolder, "");
                    if (!string.IsNullOrEmpty(picked))
                    {
                        outputFolder = picked;
                        GUI.FocusControl(null);
                    }
                }
            }

            if (EditorGUI.EndChangeCheck())
                SavePrefs();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Selected Terrains", EditorStyles.boldLabel);

            List<Terrain> terrains = SelectedTerrains();
            if (terrains.Count == 0)
            {
                EditorGUILayout.HelpBox("Select one or more Terrains in the scene.", MessageType.Info);
            }
            else
            {
                scroll = EditorGUILayout.BeginScrollView(scroll, GUILayout.MaxHeight(200));
                foreach (Terrain t in terrains)
                {
                    var (vertices, triangles) = TerrainMeshBuilder.EstimateCounts(t.terrainData, (int)density);
                    EditorGUILayout.LabelField(t.name, $"{vertices:N0} verts, {triangles:N0} tris (before holes)");
                }
                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(terrains.Count == 0 || string.IsNullOrWhiteSpace(outputFolder)))
            {
                if (GUILayout.Button(terrains.Count > 1 ? $"Export {terrains.Count} Terrains" : "Export", GUILayout.Height(28)))
                    Export(terrains, (int)density, pivot, outputFolder);
            }
        }

        // Exports each terrain to <folder>/<terrain name>.fbx. Returns the paths written.
        public static List<string> Export(IList<Terrain> terrains, int step, TerrainPivot pivot, string folder)
        {
            var written = new List<string>();
            Directory.CreateDirectory(folder);

            var options = new ExportModelOptions
            {
                ExportFormat = ExportFormat.Binary,
                ModelAnimIncludeOption = Include.Model,
                ObjectPosition = ObjectPosition.WorldAbsolute,
                KeepInstances = false,
                EmbedTextures = false,
            };

            try
            {
                for (int i = 0; i < terrains.Count; i++)
                {
                    Terrain terrain = terrains[i];
                    if (EditorUtility.DisplayCancelableProgressBar("Terrain FBX Exporter",
                            $"Exporting {terrain.name} ({i + 1}/{terrains.Count})", i / (float)terrains.Count))
                        break;

                    string path = Path.Combine(folder, SafeFileName(terrain.name) + ".fbx");
                    if (ExportOne(terrain, step, pivot, path, options))
                        written.Add(path);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            foreach (string path in written)
                Debug.Log($"Terrain FBX Exporter: wrote {path}");
            if (written.Count > 0)
            {
                string full = Path.GetFullPath(folder);
                if (full.StartsWith(Path.GetFullPath(Application.dataPath)))
                    AssetDatabase.Refresh();
            }
            return written;
        }

        static bool ExportOne(Terrain terrain, int step, TerrainPivot pivot, string path, ExportModelOptions options)
        {
            Mesh mesh = null;
            Material material = null;
            var go = new GameObject(terrain.name) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                mesh = TerrainMeshBuilder.Build(terrain, step, pivot);
                material = new Material(DefaultShader()) { name = terrain.name + "_Mat" };

                go.transform.position = pivot == TerrainPivot.TerrainCorner ? terrain.transform.position : Vector3.zero;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = material;

                string result = ModelExporter.ExportObject(path, go, options);
                if (result == null)
                {
                    Debug.LogError($"Terrain FBX Exporter: export of {terrain.name} to {path} failed.");
                    return false;
                }
                return true;
            }
            finally
            {
                DestroyImmediate(go);
                if (mesh != null) DestroyImmediate(mesh);
                if (material != null) DestroyImmediate(material);
            }
        }

        static Shader DefaultShader()
        {
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            if (rp != null && rp.defaultMaterial != null)
                return rp.defaultMaterial.shader;
            return Shader.Find("Standard");
        }

        static string SafeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
    }
}
