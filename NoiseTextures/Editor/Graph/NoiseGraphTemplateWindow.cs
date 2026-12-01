using System;
using System.Collections.Generic;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEditor.ProjectWindowCallback;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Opens from Assets/Create/Noise Graph: lists a blank graph and every template with a preview of what it bakes.
    /// Choosing one closes the window and names the new graph in the Project window, as creating any asset does.
    /// </summary>
    internal sealed class NoiseGraphTemplateWindow : EditorWindow
    {
        const string LastChoiceKey = "NoiseGraphTemplateWindow.LastChoice";
        const float Tile = 132f, Thumb = 112f, Gap = 8f;

        /// <summary>A tile: the blank graph (empty path) or a template.</summary>
        sealed class Entry
        {
            public string Path = "";
            public string Name = "Blank";
            public string Caption = "An empty graph";
            public bool IsBuiltIn;
            public NoiseGraphPreviewRenderer Renderer;
            public bool Rendered;
        }

        readonly List<Entry> entries = new List<Entry>();
        string search = "";
        string selected = "";
        Vector2 scroll;
        GUIStyle nameStyle, captionStyle;

        internal static void Open()
        {
            var window = CreateInstance<NoiseGraphTemplateWindow>();
            window.titleContent = new GUIContent("New Noise Graph");
            window.minSize = new Vector2(480, 360);
            window.ShowUtility();
            Rect main = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(640, 480);
            window.position = new Rect(main.center - size / 2, size);
            window.Focus();
        }

        void OnEnable()
        {
            selected = EditorPrefs.GetString(LastChoiceKey, "");
            Reload();
            EditorApplication.update += RenderNext;
        }

        void OnDisable()
        {
            EditorApplication.update -= RenderNext;
            foreach (Entry entry in entries) entry.Renderer?.Dispose();
            entries.Clear();
        }

        void Reload()
        {
            foreach (Entry entry in entries) entry.Renderer?.Dispose();
            entries.Clear();
            entries.Add(new Entry { Rendered = true });
            foreach (NoiseGraphTemplates.Template template in NoiseGraphTemplates.All())
                entries.Add(new Entry { Path = template.Path, Name = template.Name, IsBuiltIn = template.IsBuiltIn, Caption = "" });
            if (entries.Find(e => e.Path == selected) == null) selected = "";
        }

        /// <summary>Renders one template's preview per Editor tick, so the window opens at once and fills in.</summary>
        void RenderNext()
        {
            Entry next = entries.Find(e => !e.Rendered);
            if (next == null) return;
            next.Rendered = true;
            try
            {
                NoiseGraph graph = GraphDatabase.LoadGraph<NoiseGraph>(next.Path);
                if (graph == null)
                {
                    next.Caption = "Couldn't be loaded";
                }
                else
                {
                    List<OutputNode> outputs = graph.Outputs();
                    next.Caption = outputs.Count switch
                    {
                        0 => graph.IsSubgraph ? "Subgraph" : "No Output",
                        1 => outputs[0].Describe(),
                        _ => $"{outputs.Count} Outputs · {outputs[0].Describe()}",
                    };
                    next.Renderer = new NoiseGraphPreviewRenderer();
                    next.Renderer.Render(graph);
                }
            }
            catch (Exception exception)
            {
                next.Caption = "Preview failed";
                Debug.LogException(exception);
            }
            Repaint();
        }

        void OnGUI()
        {
            nameStyle ??= new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.UpperCenter, clipping = TextClipping.Clip };
            captionStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter, wordWrap = true, clipping = TextClipping.Clip };
            HandleKeys();

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(60))) Reload();
            }

            var visible = entries.FindAll(e => e.Path.Length == 0 || search.Length == 0
                || e.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
            float width = position.width - 16f;
            int columns = Mathf.Max(1, Mathf.FloorToInt((width - Gap) / (Tile + Gap)));
            int rows = Mathf.CeilToInt(visible.Count / (float)columns);
            float tileHeight = Thumb + 52f;

            scroll = EditorGUILayout.BeginScrollView(scroll);
            Rect area = GUILayoutUtility.GetRect(width, rows * (tileHeight + Gap) + Gap);
            for (int i = 0; i < visible.Count; i++)
            {
                var rect = new Rect(area.x + Gap + (i % columns) * (Tile + Gap), area.y + Gap + (i / columns) * (tileHeight + Gap), Tile, tileHeight);
                DrawTile(rect, visible[i]);
            }
            EditorGUILayout.EndScrollView();

            if (entries.Count == 1)
                EditorGUILayout.HelpBox("There are no templates yet. Right-click a noise graph and choose Noise Graph > Save As Template to add one.", MessageType.Info);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                Entry choice = entries.Find(e => e.Path == selected) ?? entries[0];
                GUILayout.Label(choice.Path.Length > 0 ? choice.Path : "A blank graph with no nodes", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cancel", GUILayout.Width(80))) CloseFromGUI();
                if (GUILayout.Button("Create", GUILayout.Width(80))) Create();
            }
        }

        void DrawTile(Rect rect, Entry entry)
        {
            bool isSelected = entry.Path == selected;
            if (Event.current.type == EventType.Repaint)
            {
                Color fill = isSelected ? new Color(0.24f, 0.48f, 0.9f, 0.35f) : new Color(0, 0, 0, 0.12f);
                EditorGUI.DrawRect(rect, fill);
            }

            var thumb = new Rect(rect.x + (rect.width - Thumb) / 2, rect.y + 6, Thumb, Thumb);
            Texture texture = entry.Renderer?.Texture;
            if (texture != null) EditorGUI.DrawPreviewTexture(thumb, texture);
            else
            {
                EditorGUI.DrawRect(thumb, new Color(0.12f, 0.12f, 0.12f));
                GUI.Label(thumb, entry.Path.Length == 0 ? "+" : "…", new GUIStyle(EditorStyles.largeLabel)
                    { alignment = TextAnchor.MiddleCenter, fontSize = entry.Path.Length == 0 ? 40 : 20, normal = { textColor = Color.gray } });
            }

            GUI.Label(new Rect(rect.x + 2, thumb.yMax + 4, rect.width - 4, 18), entry.Name, nameStyle);
            string caption = entry.Caption + (entry.Path.Length > 0 && !entry.IsBuiltIn ? "\nYours" : "");
            GUI.Label(new Rect(rect.x + 2, thumb.yMax + 20, rect.width - 4, 28), caption, captionStyle);

            Event e = Event.current;
            if (e.type == EventType.MouseDown && rect.Contains(e.mousePosition))
            {
                selected = entry.Path;
                e.Use();
                if (e.button == 0 && e.clickCount == 2) Create();
                else if (e.button == 1 && entry.Path.Length > 0) ShowContextMenu(entry);
                Repaint();
            }
        }

        void ShowContextMenu(Entry entry)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Show In Project"), false, () => EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(entry.Path)));
            menu.AddItem(new GUIContent("Open Template"), false, () =>
            {
                AssetDatabase.OpenAsset(AssetDatabase.LoadMainAssetAtPath(entry.Path));
                Close();
            });
            menu.AddItem(new GUIContent("Remove From Templates"), false, () =>
            {
                NoiseGraphTemplates.SetLabel(entry.Path, false);
                Reload();
            });
            menu.ShowAsContext();
        }

        void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown) return;
            if (e.keyCode == KeyCode.Escape) { e.Use(); CloseFromGUI(); }
            else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.Use(); Create(); }
        }

        /// <summary>
        /// Closes the window from OnGUI and doesn't return: closing empties entries, so the rest of OnGUI mustn't run.
        /// </summary>
        void CloseFromGUI()
        {
            Close();
            GUIUtility.ExitGUI();
        }

        void Create()
        {
            string template = selected;
            EditorPrefs.SetString(LastChoiceKey, template);
            Texture2D icon = template.Length > 0 ? AssetDatabase.GetCachedIcon(template) as Texture2D : null;
            if (icon == null) icon = EditorGUIUtility.IconContent("ScriptableObject Icon").image as Texture2D;
            string name = template.Length > 0 ? $"New {System.IO.Path.GetFileNameWithoutExtension(template)}" : "New Noise Graph";
            // Wait a tick so the Project window has focus back before it starts the rename.
            EditorApplication.delayCall += () => ProjectWindowUtil.StartNameEditingIfProjectWindowExists(default(EntityId),
                CreateInstance<CreateGraph>(), $"{name}.{NoiseGraph.AssetExtension}", icon, template);
            CloseFromGUI();
        }

        /// <summary>Makes the graph once its name is accepted; resourceFile is the template's path, empty for blank.</summary>
        sealed class CreateGraph : AssetCreationEndAction
        {
            public override void Action(EntityId entityId, string pathName, string resourceFile)
            {
                pathName = AssetDatabase.GenerateUniqueAssetPath(pathName);
                NoiseGraph graph = NoiseGraphTemplates.Create(pathName, resourceFile);
                if (graph == null)
                {
                    Debug.LogError($"Couldn't create a noise graph at {pathName}" + (string.IsNullOrEmpty(resourceFile) ? "." : $" from {resourceFile}."));
                    return;
                }
                if (string.IsNullOrEmpty(resourceFile)) GraphDatabase.SaveGraph(graph);
                ProjectWindowUtil.ShowCreatedAsset(AssetDatabase.LoadMainAssetAtPath(pathName));
            }
        }
    }
}
