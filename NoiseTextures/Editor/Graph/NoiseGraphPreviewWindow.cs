using System;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// A standalone preview of a noise graph, opened from Window ▸ Noise Graph Preview, for docking elsewhere or when
    /// the panel inside the graph window (<see cref="NoiseGraphPreviewPanels"/>) can't attach. It never opens by
    /// itself. It follows the graph last edited, or the .noisegraph selected in the Project window.
    /// </summary>
    internal class NoiseGraphPreviewWindow : EditorWindow
    {
        [SerializeField] string graphPath;
        [SerializeField] bool tiled;

        NoiseGraph graph;
        readonly NoiseGraphPreviewRenderer renderer = new NoiseGraphPreviewRenderer();
        bool stale = true;
        int stateHash;

        // Which frame, variation or slice is shown, and flipbook playback.
        int slice;
        NoisePreviewView view;
        float clip;
        // Which of the graph's Preview nodes and Outputs is shown.
        int targetIndex;
        bool playing;
        double nextFrameTime;

        /// <summary>Steps a playing flipbook at 12 frames per second.</summary>
        void Update()
        {
            if (!playing || graph == null || !renderer.IsFlipbook) return;
            double now = EditorApplication.timeSinceStartup;
            if (now < nextFrameTime) return;
            nextFrameTime = now + 1.0 / 12.0;
            slice = (slice + 1) % Mathf.Max(1, renderer.Depth);
            stale = true;
            Repaint();
        }

        [MenuItem("Window/Noise Graph Preview")]
        internal static void Open() => GetWindow<NoiseGraphPreviewWindow>("Noise Graph Preview");

        void OnEnable()
        {
            NoiseGraph.Changed += OnGraphChanged;
            Selection.selectionChanged += OnSelectionChanged;
            // After a domain reload the graph object is gone; the saved file stands in until the next edit.
            if (graph == null && !string.IsNullOrEmpty(graphPath)) Load(graphPath);
            if (graph == null) OnSelectionChanged();
        }

        void OnDisable()
        {
            NoiseGraph.Changed -= OnGraphChanged;
            Selection.selectionChanged -= OnSelectionChanged;
            renderer.Dispose();
        }

        internal void OnGraphChanged(NoiseGraph changed)
        {
            graph = changed;
            string path = GraphDatabase.GetGraphAssetPath(changed);
            if (!string.IsNullOrEmpty(path)) graphPath = path;
            stale = true;
            Repaint();
        }

        void OnSelectionChanged()
        {
            string path = Selection.activeObject ? AssetDatabase.GetAssetPath(Selection.activeObject) : null;
            if (!NoiseGraphBaker.IsGraphPath(path)) return;
            if (path == graphPath && graph != null) return;
            Load(path);
            Repaint();
        }

        void Load(string path)
        {
            try
            {
                graph = GraphDatabase.LoadGraph<NoiseGraph>(path);
            }
            catch (Exception)
            {
                graph = null;
            }
            graphPath = graph != null ? path : null;
            stale = true;
        }

        /// <summary>Catches edits that don't raise the graph's change callback, a few times a second.</summary>
        void OnInspectorUpdate()
        {
            if (graph == null) return;
            try
            {
                int hash = graph.StateHash();
                if (hash == stateHash) return;
                stateHash = hash;
                stale = true;
                Repaint();
            }
            catch (Exception)
            {
                // A graph mid-edit or unloaded; the next change or selection sorts it out.
            }
        }

        void OnGUI()
        {
            if (stale && Event.current.type == EventType.Layout)
            {
                stale = false;
                renderer.Render(graph, slice, view, clip, targetIndex);
                targetIndex = renderer.TargetIndex;
                slice = Mathf.Clamp(slice, 0, Mathf.Max(1, renderer.Depth) - 1);
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string name = string.IsNullOrEmpty(graphPath) ? "No graph" : System.IO.Path.GetFileNameWithoutExtension(graphPath);
                GUILayout.Label(name, EditorStyles.boldLabel);
                GUILayout.Label(renderer.Status, EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (renderer.Depth > 1)
                {
                    EditorGUI.BeginChangeCheck();
                    if (renderer.IsFlipbook)
                    {
                        var play = EditorGUIUtility.TrIconContent(playing ? "PauseButton" : "PlayButton", "Loop the flipbook at 12 frames per second.");
                        playing = GUILayout.Toggle(playing, play, EditorStyles.toolbarButton);
                    }
                    slice = Mathf.RoundToInt(GUILayout.HorizontalSlider(slice, 0, renderer.Depth - 1, GUILayout.Width(100f)));
                    GUILayout.Label($"{renderer.CellName} {slice + 1} / {renderer.Depth}", EditorStyles.miniLabel, GUILayout.Width(84f));
                    if (EditorGUI.EndChangeCheck()) stale = true;
                }
                EditorGUI.BeginChangeCheck();
                if (renderer.TargetLabels.Count > 1)
                    targetIndex = EditorGUILayout.Popup(targetIndex, renderer.TargetLabels.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(110f));
                view = (NoisePreviewView)EditorGUILayout.EnumPopup(view, EditorStyles.toolbarPopup, GUILayout.Width(64f));
                GUILayout.Label(new GUIContent("Clip", "Show values below this as black, like alpha clipping in a shader."), EditorStyles.miniLabel);
                clip = GUILayout.HorizontalSlider(clip, 0f, 1f, GUILayout.Width(60f));
                if (EditorGUI.EndChangeCheck()) stale = true;
                tiled = GUILayout.Toggle(tiled, new GUIContent("Tile", "Repeat the texture 2 × 2 to check that it tiles seamlessly."), EditorStyles.toolbarButton);
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton))
                {
                    stale = true;
                    Repaint();
                }
                using (new EditorGUI.DisabledScope(graph == null || string.IsNullOrEmpty(graphPath)))
                {
                    var bake = new GUIContent("Bake", "Save the Output as a PNG next to the graph, named after it. Always bakes the Output, even while a Preview node is shown.");
                    if (GUILayout.Button(bake, EditorStyles.toolbarButton))
                    {
                        NoiseGraphBaker.Bake(graph, graphPath);
                        GUIUtility.ExitGUI();
                    }
                }
            }

            if (graph == null)
            {
                EditorGUILayout.HelpBox("Edit a noise graph, or select a .noisegraph file in the Project window. " +
                                        "Create one with Assets ▸ Create ▸ Noise Graph (Prototype).", MessageType.Info);
                return;
            }

            foreach (string problem in renderer.Problems) EditorGUILayout.HelpBox(problem, MessageType.Warning);

            Rect area = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (!renderer.Texture || Event.current.type != EventType.Repaint) return;
            // Square, centred, as large as the window allows.
            float side = Mathf.Min(area.width, area.height);
            var square = new Rect(area.x + (area.width - side) * 0.5f, area.y + (area.height - side) * 0.5f, side, side);
            GUI.DrawTextureWithTexCoords(square, renderer.Texture, tiled ? new Rect(0f, 0f, 2f, 2f) : new Rect(0f, 0f, 1f, 1f), false);
        }
    }
}
