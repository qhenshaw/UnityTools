using System;
using System.Collections.Generic;
using System.IO;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Puts a floating preview panel inside every Graph Toolkit window that has a noise graph open, like Shader
    /// Graph's Main Preview. Graph Toolkit has no public way to add to its window, so the window is recognised by its
    /// internal class name and the graph by the window's title. If either stops working no panel appears; the
    /// standalone <see cref="NoiseGraphPreviewWindow"/> (Window ▸ Noise Graph Preview) still works, but only opens
    /// when asked for.
    /// </summary>
    [InitializeOnLoad]
    internal static class NoiseGraphPreviewPanels
    {
        const double ScanInterval = 1.0;
        const double PollInterval = 0.2;

        static readonly Dictionary<EditorWindow, NoiseGraphPreviewPanel> Panels = new Dictionary<EditorWindow, NoiseGraphPreviewPanel>();
        // Window title → the .noisegraph it names (null for none), so the asset search runs once per title.
        static readonly Dictionary<string, string> PathsByTitle = new Dictionary<string, string>();
        static readonly List<EditorWindow> Gone = new List<EditorWindow>();
        static double nextScan, nextPoll;

        static NoiseGraphPreviewPanels()
        {
            EditorApplication.update += Update;
            EditorApplication.projectChanged += PathsByTitle.Clear;
            AssemblyReloadEvents.beforeAssemblyReload += RemoveAll;
            NoiseGraph.Changed += OnGraphChanged;
        }

        static void Update()
        {
            double now = EditorApplication.timeSinceStartup;
            foreach (NoiseGraphPreviewPanel panel in Panels.Values) panel.Tick(now);
            if (now >= nextScan)
            {
                nextScan = now + ScanInterval;
                Scan();
            }
            if (now >= nextPoll)
            {
                nextPoll = now + PollInterval;
                foreach (NoiseGraphPreviewPanel panel in Panels.Values) panel.Poll();
            }
        }

        /// <summary>Drops panels whose window closed or moved on to another graph, and adds one to each new noise graph window.</summary>
        static void Scan()
        {
            Gone.Clear();
            foreach (KeyValuePair<EditorWindow, NoiseGraphPreviewPanel> pair in Panels)
                if (pair.Key == null || pair.Key.titleContent.text != pair.Value.WindowTitle) Gone.Add(pair.Key);
            foreach (EditorWindow window in Gone) Remove(window);

            foreach (EditorWindow window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (Panels.ContainsKey(window) || !IsGraphWindow(window)) continue;
                string path = FindGraphByTitle(window.titleContent.text);
                if (path != null) Attach(window, path, null);
            }
        }

        /// <summary>
        /// The graph as it is in the window after an edit. If no panel shows it yet (its window's title didn't name
        /// it), the focused graph window is taken to be the one being edited.
        /// </summary>
        static void OnGraphChanged(NoiseGraph graph)
        {
            string path = GraphDatabase.GetGraphAssetPath(graph);
            if (string.IsNullOrEmpty(path)) return;

            bool shown = false;
            foreach (NoiseGraphPreviewPanel panel in Panels.Values)
            {
                if (panel.GraphPath != path) continue;
                panel.SetGraph(graph);
                shown = true;
            }
            if (shown) return;

            // A graph that has just opened isn't shown yet either: the scan attaches its panel within a second.
            EditorWindow focused = EditorWindow.focusedWindow;
            if (focused != null && IsGraphWindow(focused) && !Panels.ContainsKey(focused))
                Attach(focused, path, graph);
        }

        static void Attach(EditorWindow window, string path, NoiseGraph graph)
        {
            VisualElement root = window.rootVisualElement;
            if (root == null) return;
            // One left behind by an earlier load of this code.
            root.Q(NoiseGraphPreviewPanel.ElementName)?.RemoveFromHierarchy();
            var panel = new NoiseGraphPreviewPanel(path, window.titleContent.text);
            if (graph != null) panel.SetGraph(graph);
            root.Add(panel);
            Panels[window] = panel;
        }

        static void Remove(EditorWindow window)
        {
            if (!Panels.TryGetValue(window, out NoiseGraphPreviewPanel panel)) return;
            panel.RemoveFromHierarchy();
            panel.Dispose();
            Panels.Remove(window);
        }

        static void RemoveAll()
        {
            foreach (NoiseGraphPreviewPanel panel in Panels.Values)
            {
                panel.RemoveFromHierarchy();
                panel.Dispose();
            }
            Panels.Clear();
        }

        /// <summary>True for Graph Toolkit's graph window, known only by name since the class is internal.</summary>
        static bool IsGraphWindow(EditorWindow window)
        {
            for (Type type = window.GetType(); type != null && type != typeof(EditorWindow); type = type.BaseType)
            {
                if (type.Name.StartsWith("GraphViewEditorWindow", StringComparison.Ordinal)
                    && type.Namespace != null && type.Namespace.StartsWith("Unity.GraphToolkit", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>The .noisegraph a graph window's title names (the window is titled after its file), or null.</summary>
        static string FindGraphByTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return null;
            if (PathsByTitle.TryGetValue(title, out string known)) return known;
            string name = title.TrimEnd('*', ' ');
            string fileName = name + "." + NoiseGraph.AssetExtension;
            string found = null;
            foreach (string guid in AssetDatabase.FindAssets(name))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase)) continue;
                found = path;
                break;
            }
            PathsByTitle[title] = found;
            return found;
        }
    }

    /// <summary>The floating preview: drag its title to move it and its bottom-left corner to resize it.</summary>
    internal sealed class NoiseGraphPreviewPanel : VisualElement, IDisposable
    {
        public const string ElementName = "noise-graph-preview-panel";

        const string Prefs = "NoiseGraphPreviewPanel.";
        const float MinWidth = 128f, MaxWidth = 1024f;

        public readonly string GraphPath;
        /// <summary>The window's title when the panel was added; a different title means it shows another graph now.</summary>
        public readonly string WindowTitle;

        readonly NoiseGraphPreviewRenderer renderer = new NoiseGraphPreviewRenderer();
        readonly Image image;
        readonly Label status, problems;
        readonly Button tileButton, collapseButton;
        readonly VisualElement body;

        NoiseGraph graph;
        bool stale = true;
        int stateHash;
        bool tiled, collapsed;
        float width, right, top;

        // Which frame, variation or slice is shown, and flipbook playback.
        const double FrameTime = 1.0 / 12.0;
        readonly VisualElement cellRow;
        readonly SliderInt cellSlider;
        readonly Label cellLabel;
        readonly Button playButton;
        int slice;
        bool playing;
        double nextFrameTime;
        NoisePreviewView view;
        float clip;

        // Which of the graph's Preview nodes and Outputs is shown, and a small view of each to pick from.
        const float ThumbnailSize = 56f;
        VisualElement targetStrip;
        int targetIndex;

        const string RandomizeSeedsTooltip = "Give every node's Seed a new random value. Seeds wired to a constant or variable are left alone.";
        const string AutoRemapTooltip = "Fit each Remap node wired straight into the Output to the darkest and brightest values of the whole bake " +
                                        "(every frame or slice), so the export spans exactly 0 to 1.";

        void RandomizeSeeds()
        {
            NoiseGraphActions.RandomizeSeeds(Graph());
            stale = true;
        }

        void AutoRemap()
        {
            if (NoiseGraphActions.AutoRemap(Graph()) == 0)
                Debug.LogWarning("Auto Remap found no Remap node wired straight into the Output. Add one between the image and the Output, then press Auto Remap again.");
            stale = true;
        }

        static Button ActionButton(string text, string tooltip, Action clicked) => new Button(clicked)
        {
            text = text,
            tooltip = tooltip,
            style = { flexGrow = 1f, flexBasis = 0f, height = 20f, marginLeft = 2f, marginRight = 2f, fontSize = 10f },
        };

        public NoiseGraphPreviewPanel(string graphPath, string windowTitle)
        {
            GraphPath = graphPath;
            WindowTitle = windowTitle;
            name = ElementName;

            tiled = EditorPrefs.GetBool(Prefs + "Tiled", false);
            collapsed = EditorPrefs.GetBool(Prefs + "Collapsed", false);
            width = Mathf.Clamp(EditorPrefs.GetFloat(Prefs + "Width", 256f), MinWidth, MaxWidth);
            right = EditorPrefs.GetFloat(Prefs + "Right", 12f);
            top = EditorPrefs.GetFloat(Prefs + "Top", 56f);

            var border = new Color(0.1f, 0.1f, 0.1f, 1f);
            style.position = Position.Absolute;
            style.backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.97f);
            style.borderTopColor = style.borderBottomColor = style.borderLeftColor = style.borderRightColor = border;
            style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = 1f;
            style.borderTopLeftRadius = style.borderTopRightRadius = style.borderBottomLeftRadius = style.borderBottomRightRadius = 4f;

            // Clicks and scrolling on the panel stay on the panel, instead of panning or deselecting in the graph behind it.
            RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            RegisterCallback<WheelEvent>(e => e.StopPropagation());

            var header = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, height = 22f } };
            var title = new Label("Preview")
            {
                tooltip = "Drag to move.",
                style = { flexGrow = 1f, unityFontStyleAndWeight = FontStyle.Bold, marginLeft = 6f, unityTextAlign = TextAnchor.MiddleLeft, height = 22f },
            };
            title.AddManipulator(new Dragger(delta =>
            {
                right -= delta.x;
                top += delta.y;
                Place(true);
            }));
            header.Add(title);
            header.Add(tileButton = HeaderButton("Tile", "Repeat the texture 2 × 2 to check that it tiles seamlessly.", () =>
            {
                tiled = !tiled;
                EditorPrefs.SetBool(Prefs + "Tiled", tiled);
                ApplyOptions();
            }));
            header.Add(HeaderButton("Bake", "Save the Output as a PNG next to the graph, named after it. Always bakes the Output, even while a Preview node is shown.",
                () => NoiseGraphBaker.Bake(Graph(), GraphPath)));
            header.Add(collapseButton = HeaderButton("▾", "Hide or show the image.", () =>
            {
                collapsed = !collapsed;
                EditorPrefs.SetBool(Prefs + "Collapsed", collapsed);
                ApplyOptions();
                stale = true;
            }));
            Add(header);

            body = new VisualElement();
            image = new Image { scaleMode = ScaleMode.StretchToFill };
            body.Add(image);

            // Shown only when the texture has more than one cell.
            cellRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, display = DisplayStyle.None, marginTop = 2f } };
            playButton = HeaderButton("▶", "Loop the flipbook at 12 frames per second.", () =>
            {
                playing = !playing;
                playButton.text = playing ? "❚❚" : "▶";
            });
            cellRow.Add(playButton);
            cellSlider = new SliderInt(0, 1) { style = { flexGrow = 1f, flexShrink = 1f } };
            cellSlider.RegisterValueChangedCallback(e =>
            {
                slice = e.newValue;
                stale = true;
            });
            cellRow.Add(cellSlider);
            cellLabel = new Label { style = { fontSize = 10f, minWidth = 70f, unityTextAlign = TextAnchor.MiddleRight, marginRight = 4f, color = new Color(1f, 1f, 1f, 0.7f) } };
            cellRow.Add(cellLabel);
            body.Add(cellRow);

            // What to look at: the image, one channel of an RGBA Output, or the normal or flow map Bake would write.
            var viewRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 2f } };
            var viewField = new EnumField(NoisePreviewView.RGB)
            {
                tooltip = "RGB: the image. R, G, B, A: one channel of an RGBA Output. Normal and Flow: the maps Bake writes with " +
                          "Bake Normal Map and Bake Flow Map on, using the Output's settings for them.",
                style = { width = 74f, flexShrink = 0f },
            };
            viewField.RegisterValueChangedCallback(e =>
            {
                view = (NoisePreviewView)e.newValue;
                stale = true;
            });
            viewRow.Add(viewField);
            viewRow.Add(new Label("Clip")
            {
                tooltip = "Show values below this as black, like alpha clipping in a shader. On a distance field, 0.5 shows the shape's edge.",
                style = { fontSize = 10f, marginLeft = 4f, color = new Color(1f, 1f, 1f, 0.7f) },
            });
            var clipSlider = new Slider(0f, 1f) { style = { flexGrow = 1f, flexShrink = 1f } };
            clipSlider.RegisterValueChangedCallback(e =>
            {
                clip = e.newValue;
                stale = true;
            });
            viewRow.Add(clipSlider);
            body.Add(viewRow);

            // One small view per Preview node and Output, shown only when the graph has more than one.
            targetStrip = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginTop = 2f, display = DisplayStyle.None } };
            body.Add(targetStrip);

            var actionRow = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 2f } };
            actionRow.Add(ActionButton("Randomize Seeds", RandomizeSeedsTooltip, RandomizeSeeds));
            actionRow.Add(ActionButton("Auto Remap", AutoRemapTooltip, AutoRemap));
            body.Add(actionRow);

            var footer = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            var grip = new Label("◣")
            {
                tooltip = "Drag to resize.",
                style = { fontSize = 9f, marginLeft = 2f, marginRight = 2f, color = new Color(1f, 1f, 1f, 0.5f) },
            };
            grip.AddManipulator(new Dragger(delta =>
            {
                // The panel is pinned by its right edge, so dragging the left corner outward widens it.
                width = Mathf.Clamp(width - delta.x, MinWidth, MaxWidth);
                Place(true);
            }));
            footer.Add(grip);
            status = new Label { style = { fontSize = 10f, flexGrow = 1f, flexShrink = 1f, overflow = Overflow.Hidden, color = new Color(1f, 1f, 1f, 0.7f) } };
            footer.Add(status);
            body.Add(footer);
            problems = new Label
            {
                style = { fontSize = 10f, whiteSpace = WhiteSpace.Normal, color = new Color(1f, 0.8f, 0.3f, 1f), marginLeft = 6f, marginRight = 6f, marginBottom = 4f },
            };
            body.Add(problems);
            Add(body);

            // Keeps the panel inside the window when the window shrinks.
            RegisterCallback<AttachToPanelEvent>(_ => parent?.RegisterCallback<GeometryChangedEvent>(OnParentResized));
            RegisterCallback<DetachFromPanelEvent>(_ => parent?.UnregisterCallback<GeometryChangedEvent>(OnParentResized));

            ApplyOptions();
            Place(false);
        }

        public void Dispose() => renderer.Dispose();

        /// <summary>The graph as it is in the window, from its change callback.</summary>
        public void SetGraph(NoiseGraph live)
        {
            graph = live;
            stale = true;
        }

        /// <summary>Re-renders when the graph changed since the last look, whether or not its change callback said so.</summary>
        public void Poll()
        {
            AddBakeButtons();
            if (collapsed) return;
            NoiseGraph current = Graph();
            if (current == null) return;
            try
            {
                int hash = current.StateHash();
                if (hash == stateHash && !stale) return;
                stateHash = hash;
                stale = false;
                renderer.Render(current, slice, view, clip, targetIndex, true);
            }
            catch (Exception exception)
            {
                stale = false;
                renderer.Problems.Add(exception.Message);
            }

            int depth = Mathf.Max(1, renderer.Depth);
            slice = Mathf.Clamp(slice, 0, depth - 1);
            if (!renderer.IsFlipbook && playing)
            {
                playing = false;
                playButton.text = "▶";
            }
            cellRow.style.display = depth > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            playButton.style.display = renderer.IsFlipbook ? DisplayStyle.Flex : DisplayStyle.None;
            cellSlider.highValue = depth - 1;
            cellSlider.SetValueWithoutNotify(slice);
            cellLabel.text = $"{renderer.CellName} {slice + 1} / {depth}";

            image.image = renderer.Texture;
            image.MarkDirtyRepaint();
            status.text = renderer.Status;
            targetIndex = renderer.TargetIndex;
            UpdateTargetStrip();
            problems.text = string.Join("\n", renderer.Problems);
            problems.style.display = renderer.Problems.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>Steps a playing flipbook at 12 frames per second. Only one frame is regenerated per step.</summary>
        public void Tick(double now)
        {
            if (!playing || collapsed || now < nextFrameTime) return;
            nextFrameTime = now + FrameTime;
            slice = (slice + 1) % Mathf.Max(1, renderer.Depth);
            stale = true;
            Poll();
        }

        const string BakeButtonName = "noise-graph-bake-button";

        /// <summary>
        /// Adds a Bake button to the Output node. Graph Toolkit has no public way to put a control on a node, so the
        /// node is found in the window's UI by Graph Toolkit's own style classes and its title; the graph view rebuilds
        /// its nodes now and then, so this is checked on every poll.
        /// </summary>
        void AddBakeButtons()
        {
            if (parent == null) return;
            NoiseGraph current = Graph();
            parent.Query<VisualElement>(className: "ge-node").ForEach(node =>
            {
                Label title = node.Q(className: "ge-node-title-part")?.Q<Label>();
                if (title == null || title.text != "Output") return;
                VisualElement controls = node.Q(BakeButtonName);
                if (controls == null)
                {
                    controls = BuildOutputControls();
                    node.Add(controls);
                }
                UpdateOutputControls(controls, current);
            });
        }

        /// <summary>The row of small views: one per target, the shown one outlined. Click one to show it.</summary>
        void UpdateTargetStrip()
        {
            int count = renderer.Thumbnails.Count;
            targetStrip.style.display = count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
            while (targetStrip.childCount > count) targetStrip.RemoveAt(targetStrip.childCount - 1);
            while (targetStrip.childCount < count)
            {
                int index = targetStrip.childCount;
                var thumbnail = new Image
                {
                    scaleMode = ScaleMode.StretchToFill,
                    style =
                    {
                        width = ThumbnailSize, height = ThumbnailSize, marginLeft = 2f, marginRight = 2f, marginBottom = 2f,
                        borderTopWidth = 2f, borderBottomWidth = 2f, borderLeftWidth = 2f, borderRightWidth = 2f,
                    },
                };
                thumbnail.RegisterCallback<PointerDownEvent>(e =>
                {
                    targetIndex = index;
                    stale = true;
                    e.StopPropagation();
                });
                targetStrip.Add(thumbnail);
            }
            for (int i = 0; i < count; i++)
            {
                var thumbnail = (Image)targetStrip[i];
                thumbnail.image = renderer.Thumbnails[i];
                thumbnail.tooltip = i < renderer.TargetLabels.Count ? renderer.TargetLabels[i] : "";
                Color outline = i == renderer.TargetIndex ? new Color(0.35f, 0.6f, 1f, 1f) : new Color(0f, 0f, 0f, 0.6f);
                thumbnail.style.borderTopColor = thumbnail.style.borderBottomColor = thumbnail.style.borderLeftColor = thumbnail.style.borderRightColor = outline;
                thumbnail.MarkDirtyRepaint();
            }
        }

        const string SummaryName = "noise-graph-output-summary";
        const string ErrorsName = "noise-graph-output-errors";
        const string WarningsName = "noise-graph-output-warnings";
        const string FitCubeName = "noise-graph-fit-cube";
        const string BakeName = "noise-graph-bake";

        /// <summary>
        /// What the Output node gets under its settings: what will be baked, anything wrong with its size and grid
        /// (with a button to fix a volume that isn't a cube), then Bake and the whole-graph actions.
        /// </summary>
        VisualElement BuildOutputControls()
        {
            var controls = new VisualElement { name = BakeButtonName, style = { marginLeft = 6f, marginRight = 6f, marginTop = 4f, marginBottom = 8f } };
            controls.Add(new Label
            {
                name = SummaryName,
                style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 11f, whiteSpace = WhiteSpace.Normal, marginLeft = 2f, marginRight = 2f, marginBottom = 3f },
            });
            controls.Add(new Label
            {
                name = ErrorsName,
                style = { fontSize = 10f, whiteSpace = WhiteSpace.Normal, color = new Color(1f, 0.42f, 0.38f, 1f), marginLeft = 2f, marginRight = 2f, marginBottom = 3f },
            });
            controls.Add(new Label
            {
                name = WarningsName,
                style = { fontSize = 10f, whiteSpace = WhiteSpace.Normal, color = new Color(1f, 0.8f, 0.3f, 1f), marginLeft = 2f, marginRight = 2f, marginBottom = 3f },
            });
            var fit = new Button(() =>
            {
                NoiseGraphActions.FitCube(Graph());
                stale = true;
            })
            {
                name = FitCubeName,
                text = "Fit Columns × Rows To A Cube",
                tooltip = "Sets Columns and Rows so the volume is as deep as each slice is wide.",
                style = { height = 20f, marginLeft = 2f, marginRight = 2f, marginBottom = 3f, fontSize = 10f },
            };
            controls.Add(fit);
            controls.Add(new Button(() => NoiseGraphBaker.Bake(Graph(), GraphPath))
            {
                name = BakeName,
                text = "Bake",
                tooltip = "Save the texture next to the graph, named after it, with its normal and flow maps if those are switched on.",
                style = { height = 24f, marginLeft = 2f, marginRight = 2f, marginBottom = 2f },
            });
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            row.Add(ActionButton("Randomize Seeds", RandomizeSeedsTooltip, RandomizeSeeds));
            row.Add(ActionButton("Auto Remap", AutoRemapTooltip, AutoRemap));
            controls.Add(row);
            return controls;
        }

        readonly List<string> layoutMessages = new List<string>();

        /// <summary>
        /// Brings an Output node's summary, problems and buttons up to date. There's no telling from the window which
        /// Output node an element belongs to, so with several Outputs each one shows the summary of all of them.
        /// </summary>
        void UpdateOutputControls(VisualElement controls, NoiseGraph current)
        {
            if (current == null) return;
            List<OutputNode> outputs = current.Outputs();
            if (outputs.Count == 0) return;

            layoutMessages.Clear();
            bool canFit = false;
            foreach (OutputNode output in outputs)
            {
                string name = output.BakeName(System.IO.Path.GetFileNameWithoutExtension(GraphPath));
                layoutMessages.Add(outputs.Count > 1 ? $"{name}: {output.Describe()}" : output.Describe());
                canFit |= output.CanFitCube;
            }
            SetMessages(controls.Q<Label>(SummaryName), layoutMessages);

            layoutMessages.Clear();
            current.Errors(layoutMessages);
            bool blocked = layoutMessages.Count > 0;
            SetMessages(controls.Q<Label>(ErrorsName), layoutMessages);
            layoutMessages.Clear();
            current.Warnings(layoutMessages);
            SetMessages(controls.Q<Label>(WarningsName), layoutMessages);

            controls.Q<Button>(FitCubeName).style.display = canFit ? DisplayStyle.Flex : DisplayStyle.None;
            // A texture that can't be imported can't be baked.
            controls.Q<Button>(BakeName).SetEnabled(!blocked);
        }

        static void SetMessages(Label label, List<string> messages)
        {
            string text = string.Join("\n", messages);
            if (label.text != text) label.text = text;
            label.style.display = messages.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>The live graph when an edit has supplied it, else the one loaded from the file.</summary>
        NoiseGraph Graph()
        {
            if (graph != null) return graph;
            try
            {
                graph = GraphDatabase.LoadGraph<NoiseGraph>(GraphPath);
            }
            catch (Exception)
            {
                graph = null;
            }
            return graph;
        }

        void OnParentResized(GeometryChangedEvent _) => Place(false);

        /// <summary>Applies the position and size, kept inside the window, and optionally remembers them.</summary>
        void Place(bool save)
        {
            if (parent != null && parent.resolvedStyle.width > 0f)
            {
                right = Mathf.Clamp(right, 0f, Mathf.Max(0f, parent.resolvedStyle.width - width));
                top = Mathf.Clamp(top, 0f, Mathf.Max(0f, parent.resolvedStyle.height - 24f));
            }
            style.right = right;
            style.top = top;
            style.width = width;
            image.style.width = width - 2f;
            image.style.height = width - 2f;
            if (!save) return;
            EditorPrefs.SetFloat(Prefs + "Right", right);
            EditorPrefs.SetFloat(Prefs + "Top", top);
            EditorPrefs.SetFloat(Prefs + "Width", width);
        }

        void ApplyOptions()
        {
            image.uv = tiled ? new Rect(0f, 0f, 2f, 2f) : new Rect(0f, 0f, 1f, 1f);
            tileButton.style.backgroundColor = tiled ? new Color(0.27f, 0.38f, 0.49f, 1f) : new StyleColor(StyleKeyword.Null);
            body.style.display = collapsed ? DisplayStyle.None : DisplayStyle.Flex;
            collapseButton.text = collapsed ? "▸" : "▾";
            image.MarkDirtyRepaint();
        }

        static Button HeaderButton(string text, string tooltip, Action clicked) => new Button(clicked)
        {
            text = text,
            tooltip = tooltip,
            style = { height = 18f, marginLeft = 1f, marginRight = 1f, paddingLeft = 5f, paddingRight = 5f, fontSize = 10f },
        };

        /// <summary>Reports pointer drags on its element as movement deltas, in pixels.</summary>
        sealed class Dragger : PointerManipulator
        {
            readonly Action<Vector2> dragged;
            bool active;
            Vector3 last;

            public Dragger(Action<Vector2> dragged) => this.dragged = dragged;

            protected override void RegisterCallbacksOnTarget()
            {
                target.RegisterCallback<PointerDownEvent>(OnDown);
                target.RegisterCallback<PointerMoveEvent>(OnMove);
                target.RegisterCallback<PointerUpEvent>(OnUp);
            }

            protected override void UnregisterCallbacksFromTarget()
            {
                target.UnregisterCallback<PointerDownEvent>(OnDown);
                target.UnregisterCallback<PointerMoveEvent>(OnMove);
                target.UnregisterCallback<PointerUpEvent>(OnUp);
            }

            void OnDown(PointerDownEvent e)
            {
                if (e.button != 0) return;
                active = true;
                last = e.position;
                target.CapturePointer(e.pointerId);
                e.StopPropagation();
            }

            void OnMove(PointerMoveEvent e)
            {
                if (!active || !target.HasPointerCapture(e.pointerId)) return;
                Vector2 delta = e.position - last;
                last = e.position;
                dragged(delta);
                e.StopPropagation();
            }

            void OnUp(PointerUpEvent e)
            {
                if (!active) return;
                active = false;
                target.ReleasePointer(e.pointerId);
                e.StopPropagation();
            }
        }
    }
}
