using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// Tools > UnityTools > Code Map. An interactive map of how scripts depend on each other, with rules that flag
    /// circular dependencies, SOLID violations, coupling hot spots and Unity-specific smells.
    /// By default it scans the open project's compiled scripts (<see cref="ProjectCodeModelSource"/>); a built-in
    /// sample project is still available from the source menu.
    /// </summary>
    public class CodeMapWindow : EditorWindow
    {
        private const string Folder = "Packages/com.qhenshaw.unitytools/CodeMap/Editor/UI/";
        private const string UxmlPath = Folder + "CodeMapWindow.uxml";
        private const string UssPath = Folder + "CodeMapWindow.uss";

        private enum View
        {
            Graph,
            Matrix,
        }

        [SerializeField] private string _selected;
        [SerializeField] private View _view = View.Graph;
        [SerializeField] private NodeColorMode _colorMode = NodeColorMode.Assembly;
        [SerializeField] private bool _focus;
        [SerializeField] private int _sourceIndex;

        private readonly ICodeModelSource[] _sources =
        {
            new ProjectCodeModelSource(includePackages: false),
            new ProjectCodeModelSource(includePackages: true),
            new SampleCodeModelSource(),
        };

        /// <summary>More types than this and the matrix asks for Focus or a search instead (it builds a cell per pair).</summary>
        private const int MatrixLimit = 150;

        private ICodeModelSource Source => _sources[Mathf.Clamp(_sourceIndex, 0, _sources.Length - 1)];
        private CodeMapSettings _settings;
        private AnalysisReport _report;
        private CodeIssue _selectedIssue;
        private readonly HashSet<DependencyKind> _edgeKinds = new HashSet<DependencyKind>((DependencyKind[])Enum.GetValues(typeof(DependencyKind)));
        private string _search = "";
        private readonly List<CodeIssue> _visibleIssues = new List<CodeIssue>();
        private bool _syncingIssueList;

        private CodeGraphView _graph;
        private DependencyMatrixView _matrix;
        private VisualElement _viewHost;
        private VisualElement _summary;
        private ScrollView _tree;
        private VisualElement _legend;
        private ListView _issueList;
        private Label _issuesTitle;
        private ScrollView _inspector;
        private ToolbarToggle _tabGraph, _tabMatrix, _focusToggle;
        private ToolbarToggle _filterError, _filterWarning, _filterInfo;
        private Toggle _onlySelected;
        private ToolbarMenu _colorMenu;
        private ToolbarMenu _sourceMenu;
        private readonly Dictionary<string, VisualElement> _treeRows = new Dictionary<string, VisualElement>();

        [MenuItem("Tools/UnityTools/Code Map")]
        public static void Open()
        {
            var window = GetWindow<CodeMapWindow>();
            window.titleContent = new GUIContent("Code Map", EditorGUIUtility.IconContent("cs Script Icon").image);
            window.minSize = new Vector2(900, 500);
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.AddToClassList("cm-root");
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlPath);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(UssPath);
            if (tree == null)
            {
                root.Add(new HelpBox($"Couldn't load {UxmlPath}. Is the package installed as com.qhenshaw.unitytools?", HelpBoxMessageType.Error));
                return;
            }
            tree.CloneTree(root);
            if (sheet != null) root.styleSheets.Add(sheet);

            _viewHost = root.Q("view-host");
            _summary = root.Q("summary");
            _tree = root.Q<ScrollView>("type-tree");
            _legend = root.Q("legend");
            _issueList = root.Q<ListView>("issue-list");
            _issuesTitle = root.Q<Label>("issues-title");
            _inspector = root.Q<ScrollView>("inspector");

            _graph = new CodeGraphView();
            _graph.NodeSelected += id => Select(id, centre: false, clearIssue: true);
            _matrix = new DependencyMatrixView();
            _matrix.TypeSelected += id => Select(id, centre: false, clearIssue: true);

            SetUpToolbar(root);
            SetUpIssueList(root);
            Analyze();
        }

        // ---------------------------------------------------------------- toolbar

        private void SetUpToolbar(VisualElement root)
        {
            _sourceMenu = root.Q<ToolbarMenu>("source-menu");
            for (int i = 0; i < _sources.Length; i++)
            {
                int index = i;
                _sourceMenu.menu.AppendAction(_sources[i].DisplayName, _ =>
                {
                    _sourceIndex = index;
                    _selected = null;
                    Analyze();
                }, _ => _sourceIndex == index ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            _sourceMenu.menu.AppendSeparator();
            _sourceMenu.menu.AppendAction("Source files (Roslyn) - coming soon", _ => { }, DropdownMenuAction.Status.Disabled);

            root.Q<ToolbarButton>("analyze").clicked += Analyze;

            _tabGraph = root.Q<ToolbarToggle>("tab-graph");
            _tabMatrix = root.Q<ToolbarToggle>("tab-matrix");
            // Tabs: clicking the active one keeps it on.
            _tabGraph.RegisterValueChangedCallback(_ => SetView(View.Graph));
            _tabMatrix.RegisterValueChangedCallback(_ => SetView(View.Matrix));

            _colorMenu = root.Q<ToolbarMenu>("color-menu");
            foreach (NodeColorMode mode in Enum.GetValues(typeof(NodeColorMode)))
            {
                NodeColorMode m = mode;
                _colorMenu.menu.AppendAction(ObjectNames.NicifyVariableName(m.ToString()), _ =>
                {
                    _colorMode = m;
                    _graph.ColorMode = m;
                    UpdateColorMenuText();
                    BuildLegend();
                }, _ => _colorMode == m ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            UpdateColorMenuText();

            var edgeMenu = root.Q<ToolbarMenu>("edge-menu");
            foreach (DependencyKind kind in Enum.GetValues(typeof(DependencyKind)))
            {
                DependencyKind k = kind;
                edgeMenu.menu.AppendAction(ObjectNames.NicifyVariableName(k.ToString()), _ =>
                {
                    if (!_edgeKinds.Remove(k)) _edgeKinds.Add(k);
                    _graph.SetEdgeKinds(_edgeKinds);
                }, _ => _edgeKinds.Contains(k) ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }

            _focusToggle = root.Q<ToolbarToggle>("focus-toggle");
            _focusToggle.SetValueWithoutNotify(_focus);
            _focusToggle.RegisterValueChangedCallback(e =>
            {
                _focus = e.newValue;
                RefreshView();
                RefreshInspector();
            });

            var rulesMenu = root.Q<ToolbarMenu>("rules-menu");
            foreach (ICodeRule rule in CodeRules.All())
            {
                string id = rule.Id;
                rulesMenu.menu.AppendAction($"{rule.Principle}/{rule.Id} {rule.Title}", _ =>
                {
                    if (!_settings.DisabledRules.Remove(id)) _settings.DisabledRules.Add(id);
                    Analyze();
                }, _ => _settings.DisabledRules.Contains(id) ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Checked);
            }
            rulesMenu.menu.AppendSeparator();
            rulesMenu.menu.AppendAction("Thresholds and layer rules... (coming soon)", _ => { }, DropdownMenuAction.Status.Disabled);

            var exportMenu = root.Q<ToolbarMenu>("export-menu");
            DropdownMenuAction.Status HasReport(DropdownMenuAction _) => _report != null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;
            exportMenu.menu.AppendAction("Copy report as Markdown", _ => EditorGUIUtility.systemCopyBuffer = CodeMapExport.Markdown(_report), HasReport);
            exportMenu.menu.AppendAction("Copy graph as Graphviz DOT", _ => EditorGUIUtility.systemCopyBuffer = CodeMapExport.Dot(_report), HasReport);
            exportMenu.menu.AppendAction("Save report as Markdown...", _ =>
            {
                string path = EditorUtility.SaveFilePanel("Save Code Map report", "", "CodeMapReport.md", "md");
                if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, CodeMapExport.Markdown(_report));
            }, HasReport);

            var search = root.Q<ToolbarSearchField>("search");
            search.RegisterValueChangedCallback(e =>
            {
                _search = e.newValue ?? "";
                _graph.SetSearch(_search);
                FilterTree();
            });
        }

        private void UpdateColorMenuText() => _colorMenu.text = "Color: " + ObjectNames.NicifyVariableName(_colorMode.ToString());

        private void SetView(View view)
        {
            _view = view;
            _tabGraph.SetValueWithoutNotify(view == View.Graph);
            _tabMatrix.SetValueWithoutNotify(view == View.Matrix);
            RefreshView();
        }

        // ---------------------------------------------------------------- analysis

        private void Analyze()
        {
            ICodeModelSource source = Source;
            _sourceMenu.text = source.DisplayName;
            // Layer rules are project specific; only the sample ships with some until they are configurable.
            var disabled = _settings?.DisabledRules.ToList() ?? new List<string>();
            _settings = new CodeMapSettings();
            _settings.DisabledRules.UnionWith(disabled);
            if (source is SampleCodeModelSource) SampleCodeModelSource.AddLayerRules(_settings);

            CodeModel model;
            try
            {
                model = source.Build();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                ShowMessage($"Couldn't read {source.DisplayName}: {e.Message}");
                return;
            }
            if (model.Types.Count == 0)
            {
                ShowMessage(source is ProjectCodeModelSource p && p.DisplayName == "This project"
                    ? "No compiled scripts found under Assets (Assets/Plugins is left out). Pick \"This project, plugins and packages\" or the sample project from the source menu."
                    : $"No scripts found in {source.DisplayName}.");
                return;
            }
            _report = CodeAnalyzer.Analyze(model, _settings);
            if (_selected != null && model.Find(_selected) == null) _selected = null;
            _selectedIssue = null;

            _graph.ColorMode = _colorMode;
            _graph.SetEdgeKinds(_edgeKinds);
            BuildSummary();
            BuildTree();
            BuildLegend();
            SetView(_view);
            RefreshIssues();
            RefreshInspector();
        }

        private ICollection<string> VisibleTypes()
        {
            if (!_focus || _selected == null) return _report.Model.Types.Select(t => t.Id).ToList();
            var set = new HashSet<string> { _selected };
            set.UnionWith(_report.Model.DependenciesOf(_selected));
            set.UnionWith(_report.Model.DependentsOf(_selected));
            return set;
        }

        /// <summary>Replaces everything with a message, for an empty project or a failed scan.</summary>
        private void ShowMessage(string message)
        {
            _report = null;
            _selected = null;
            _selectedIssue = null;
            _viewHost.Clear();
            _viewHost.Add(new HelpBox(message, HelpBoxMessageType.Info));
            _summary.Clear();
            _tree.Clear();
            _treeRows.Clear();
            _visibleIssues.Clear();
            _issueList.Rebuild();
            _issuesTitle.text = "Issues";
            _inspector.Clear();
        }

        /// <summary>Makes this the only child of the view host, without detaching it if it is already there.</summary>
        private void ShowInHost(VisualElement view)
        {
            if (_viewHost.childCount == 1 && _viewHost[0] == view) return;
            _viewHost.Clear();
            _viewHost.Add(view);
        }

        private void RefreshView()
        {
            if (_report == null) return;
            ICollection<string> visible = VisibleTypes();
            if (_view == View.Matrix && visible.Count > MatrixLimit)
            {
                ShowInHost(new HelpBox($"{visible.Count} types is too many for the matrix (limit {MatrixLimit}). Select a type and turn on Focus, or use the graph.", HelpBoxMessageType.Info));
                return;
            }
            if (_view == View.Graph)
            {
                ShowInHost(_graph);
                _graph.SetGraph(_report, visible);
                _graph.SetSelection(_selected);
                _graph.SetHighlightIssue(_selectedIssue);
                _graph.SetSearch(_search);
            }
            else
            {
                ShowInHost(_matrix);
                _matrix.SetGraph(_report, visible);
                _matrix.SetSelection(_selected);
            }
        }

        private void Select(string id, bool centre, bool clearIssue)
        {
            _selected = id;
            if (clearIssue && _selectedIssue != null)
            {
                _selectedIssue = null;
                _graph.SetHighlightIssue(null);
                _syncingIssueList = true;
                _issueList.ClearSelection();
                _syncingIssueList = false;
            }

            if (_focus) RefreshView();
            else
            {
                _graph.SetSelection(id, centre);
                _matrix.SetSelection(id);
            }

            foreach (KeyValuePair<string, VisualElement> kv in _treeRows) kv.Value.EnableInClassList("cm-tree-row--selected", kv.Key == id);
            if (_onlySelected.value) RefreshIssues();
            RefreshInspector();
        }

        // ---------------------------------------------------------------- summary, tree, legend

        private void BuildSummary()
        {
            _summary.Clear();
            CodeModel model = _report.Model;
            int deps = model.Edges.Select(e => (e.From, e.To)).Distinct().Count();
            _summary.Add(Text($"{model.Name}: {model.Types.Count} types in {model.Assemblies.Count()} assemblies, {deps} dependencies, " +
                              $"{_report.TypeCycles.Count} cycles", "cm-summary__text"));
            _summary.Add(Chip($"{_report.Count(IssueSeverity.Error)} errors", CodeMapColors.Error));
            _summary.Add(Chip($"{_report.Count(IssueSeverity.Warning)} warnings", CodeMapColors.Warning));
            _summary.Add(Chip($"{_report.Count(IssueSeverity.Info)} info", CodeMapColors.Info));
        }

        private void BuildTree()
        {
            _tree.Clear();
            _treeRows.Clear();
            List<string> assemblies = _report.Model.Assemblies.OrderBy(a => a).ToList();
            foreach (string assembly in assemblies)
            {
                List<TypeNode> types = _report.Model.Types.Where(t => t.Assembly == assembly).OrderBy(t => t.Name).ToList();
                var foldout = new Foldout { text = $"{assembly}  ({types.Count})", value = true, viewDataKey = "cm-tree-" + assembly };
                foldout.AddToClassList("cm-tree-assembly");
                var swatch = new VisualElement();
                swatch.AddToClassList("cm-tree-assembly-swatch");
                swatch.style.backgroundColor = CodeMapColors.ForAssembly(assemblies.IndexOf(assembly));
                foldout.Q<Toggle>().Q(className: "unity-toggle__input")?.Add(swatch);

                foreach (TypeNode type in types)
                {
                    var row = new VisualElement { tooltip = type.FullName };
                    row.AddToClassList("cm-tree-row");
                    var glyph = new Label(CodeMapColors.Glyph(type.Kind));
                    glyph.AddToClassList("cm-glyph");
                    glyph.style.backgroundColor = CodeMapColors.ForKind(type.Kind);
                    row.Add(glyph);
                    row.Add(Text(type.Name, "cm-tree-name"));
                    int count = _report.IssuesFor(type.Id).Count;
                    if (count > 0)
                    {
                        Label badge = Text(count.ToString(), "cm-count");
                        badge.style.backgroundColor = CodeMapColors.ForSeverity(_report.WorstSeverity(type.Id));
                        row.Add(badge);
                    }
                    string id = type.Id;
                    row.RegisterCallback<ClickEvent>(_ => Select(id, centre: true, clearIssue: true));
                    row.EnableInClassList("cm-tree-row--selected", id == _selected);
                    _treeRows[id] = row;
                    foldout.Add(row);
                }
                _tree.Add(foldout);
            }
            FilterTree();
        }

        private void FilterTree()
        {
            foreach (KeyValuePair<string, VisualElement> kv in _treeRows)
            {
                bool match = _search.Length == 0 || _report.Model.Find(kv.Key).Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
                kv.Value.EnableInClassList("cm-tree-row--hidden", !match);
            }
        }

        private void BuildLegend()
        {
            _legend.Clear();
            LegendRow(CodeMapColors.Edge, "depends on (arrow points to the dependency)");
            LegendRow(CodeMapColors.Error, "part of a circular dependency");
            LegendRow(CodeMapColors.Outgoing, "selected type uses");
            LegendRow(CodeMapColors.Incoming, "uses the selected type");
            _legend.Add(Text("Dashed: static access or GetComponent/Find. Hollow arrow: inherits or implements.", "cm-legend-label"));
            if (_colorMode == NodeColorMode.Instability)
                _legend.Add(Text("Node colour: green = stable (depended on), red = unstable (depends on others).", "cm-legend-label"));
            else if (_colorMode == NodeColorMode.Issues)
                _legend.Add(Text("Node colour: worst issue on the type, green when it has none.", "cm-legend-label"));
            else if (_colorMode == NodeColorMode.Kind)
                _legend.Add(Text("Node colour matches the kind glyph in the list above.", "cm-legend-label"));
        }

        private void LegendRow(Color color, string label)
        {
            var row = new VisualElement();
            row.AddToClassList("cm-legend-row");
            var swatch = new VisualElement();
            swatch.AddToClassList("cm-legend-swatch");
            swatch.style.backgroundColor = color;
            row.Add(swatch);
            row.Add(Text(label, "cm-legend-label"));
            _legend.Add(row);
        }

        // ---------------------------------------------------------------- issues

        private void SetUpIssueList(VisualElement root)
        {
            _filterError = root.Q<ToolbarToggle>("filter-error");
            _filterWarning = root.Q<ToolbarToggle>("filter-warning");
            _filterInfo = root.Q<ToolbarToggle>("filter-info");
            _onlySelected = root.Q<Toggle>("only-selected");
            foreach (ToolbarToggle t in new[] { _filterError, _filterWarning, _filterInfo }) t.RegisterValueChangedCallback(_ => RefreshIssues());
            _onlySelected.RegisterValueChangedCallback(_ => RefreshIssues());

            _issueList.itemsSource = _visibleIssues;
            _issueList.makeItem = () =>
            {
                var row = new VisualElement();
                row.AddToClassList("cm-issue-row");
                var dot = new VisualElement { name = "dot" };
                dot.AddToClassList("cm-severity");
                row.Add(dot);
                row.Add(Text("", "cm-issue-rule", "rule"));
                row.Add(Text("", "cm-pill", "principle"));
                row.Add(Text("", "cm-issue-message", "message"));
                return row;
            };
            _issueList.bindItem = (element, index) =>
            {
                CodeIssue issue = _visibleIssues[index];
                element.Q("dot").style.backgroundColor = CodeMapColors.ForSeverity(issue.Severity);
                element.Q<Label>("rule").text = issue.RuleId;
                element.Q<Label>("principle").text = issue.Principle;
                element.Q<Label>("message").text = issue.Message;
                element.tooltip = $"{issue.RuleTitle}: {issue.Message}\n\n{issue.Advice}";
            };
            _issueList.selectionChanged += items =>
            {
                if (_syncingIssueList) return;
                CodeIssue issue = items.OfType<CodeIssue>().FirstOrDefault();
                if (issue == null) return;
                _selectedIssue = issue;
                _graph.SetHighlightIssue(issue);
                Select(issue.TypeIds.FirstOrDefault(), centre: true, clearIssue: false);
            };
        }

        private void RefreshIssues()
        {
            if (_report == null) return;
            _visibleIssues.Clear();
            _visibleIssues.AddRange(_report.Issues.Where(i =>
                (i.Severity != IssueSeverity.Error || _filterError.value) &&
                (i.Severity != IssueSeverity.Warning || _filterWarning.value) &&
                (i.Severity != IssueSeverity.Info || _filterInfo.value) &&
                (!_onlySelected.value || _selected == null || i.TypeIds.Contains(_selected))));
            _issuesTitle.text = $"Issues ({_visibleIssues.Count})";
            _syncingIssueList = true;
            _issueList.Rebuild();
            int index = _visibleIssues.IndexOf(_selectedIssue);
            if (index >= 0) _issueList.SetSelectionWithoutNotify(new[] { index });
            else _issueList.ClearSelection();
            _syncingIssueList = false;
        }

        // ---------------------------------------------------------------- inspector

        private void RefreshInspector()
        {
            _inspector.Clear();
            TypeNode type = _report?.Model.Find(_selected);
            if (type == null)
            {
                BuildOverview();
                return;
            }

            TypeMetrics m = _report.Metrics[type.Id];
            _inspector.Add(Text(type.Name, "cm-insp-title"));
            _inspector.Add(Text($"{CodeGraphView.KindLabel(type.Kind)} · {type.Namespace} · {type.Assembly}", "cm-insp-sub"));
            _inspector.Add(Text(type.ScriptPath, "cm-insp-path"));

            var buttons = new VisualElement();
            buttons.AddToClassList("cm-insp-buttons");
            var script = string.IsNullOrEmpty(type.ScriptPath) ? null : AssetDatabase.LoadAssetAtPath<MonoScript>(type.ScriptPath);
            var open = new Button(() => AssetDatabase.OpenAsset(script)) { text = "Open Script" };
            open.SetEnabled(script != null);
            if (script == null) open.tooltip = Source is SampleCodeModelSource ? "The sample project's scripts don't exist." : "No script file was found for this type.";
            buttons.Add(open);
            buttons.Add(new Button(() => _focusToggle.value = !_focusToggle.value) { text = _focus ? "Show All" : "Focus" });
            _inspector.Add(buttons);

            Section("Metrics");
            var grid = new VisualElement();
            grid.AddToClassList("cm-metrics");
            grid.Add(Metric(type.Lines.ToString(), "lines", type.Lines > _settings.GodClassLines));
            grid.Add(Metric(type.Methods.ToString(), "methods", type.Methods > _settings.GodClassMethods));
            grid.Add(Metric(type.Fields.ToString(), "fields", type.Fields > _settings.GodClassFields));
            grid.Add(Metric(m.Ce.ToString(), "uses (Ce)", m.Ce > _settings.HighCouplingCe));
            grid.Add(Metric(m.Ca.ToString(), "used by (Ca)", false));
            grid.Add(Metric(m.Instability.ToString("0.00"), "instability", false));
            grid.Add(Metric(type.Lcom.ToString("0.00"), "LCOM", type.Lcom >= _settings.LowCohesionLcom && type.Methods >= _settings.LowCohesionMinMethods));
            grid.Add(Metric(m.InheritanceDepth.ToString(), "inheritance depth", m.InheritanceDepth >= _settings.DeepInheritance));
            grid.Add(Metric(m.ConcreteDependencies + "/" + m.Ce, "concrete deps", false));
            _inspector.Add(grid);

            List<string> loop = _report.TypeCycles.Any(c => c.Contains(type.Id)) ? CycleFinder.ShortestLoop(type.Id, _report.Model.DependenciesOf) : null;
            if (loop != null)
            {
                Section("Shortest loop through this type");
                _inspector.Add(Text(string.Join(" → ", loop.Select(id => _report.Model.Find(id).Name)), "cm-loop"));
            }

            IReadOnlyList<CodeIssue> issues = _report.IssuesFor(type.Id);
            Section($"Issues ({issues.Count})");
            if (issues.Count == 0) _inspector.Add(Text("No issues.", "cm-insp-sub"));
            foreach (CodeIssue issue in issues)
            {
                var card = new VisualElement();
                card.AddToClassList("cm-insp-issue");
                card.style.borderLeftColor = CodeMapColors.ForSeverity(issue.Severity);
                card.Add(Text($"{issue.RuleTitle}  ·  {issue.Principle}  ·  {issue.RuleId}", "cm-insp-issue__title"));
                card.Add(Text(issue.Message, "cm-insp-issue__text"));
                card.Add(Text(issue.Advice, "cm-insp-issue__advice"));
                CodeIssue captured = issue;
                card.RegisterCallback<ClickEvent>(_ =>
                {
                    _selectedIssue = captured;
                    _graph.SetHighlightIssue(captured);
                    RefreshIssues();
                });
                _inspector.Add(card);
            }

            DependencyList("Uses", _report.Model.Outgoing(type.Id), e => e.To);
            DependencyList("Used by", _report.Model.Incoming(type.Id), e => e.From);
        }

        private void DependencyList(string title, IReadOnlyList<DependencyEdge> edges, Func<DependencyEdge, string> other)
        {
            List<IGrouping<string, DependencyEdge>> groups = edges.GroupBy(other).OrderBy(g => _report.Model.Find(g.Key).Name).ToList();
            Section($"{title} ({groups.Count})");
            foreach (IGrouping<string, DependencyEdge> g in groups)
            {
                string id = g.Key;
                var row = new VisualElement();
                row.AddToClassList("cm-dep-row");
                DependencyEdge first = g.First();
                row.EnableInClassList("cm-dep-row--cycle", _report.IsCycleEdge(first.From, first.To));
                row.Add(Text(_report.Model.Find(id).Name, "cm-dep-name"));
                row.Add(Text(string.Join(", ", g.Select(e => e.Count > 1 ? $"{ObjectNames.NicifyVariableName(e.Kind.ToString())} ×{e.Count}" : ObjectNames.NicifyVariableName(e.Kind.ToString()))), "cm-dep-kind"));
                row.RegisterCallback<ClickEvent>(_ => Select(id, centre: true, clearIssue: true));
                _inspector.Add(row);
            }
        }

        private void BuildOverview()
        {
            if (_report == null) return;
            _inspector.Add(Text("Overview", "cm-insp-title"));
            _inspector.Add(Text("Select a script in the list, graph or matrix to see its metrics, issues and dependencies.", "cm-insp-empty"));

            Section("Assembly dependencies");
            foreach (string assembly in _report.Model.Assemblies.OrderBy(a => a))
            {
                List<string> deps = CodeAnalyzer.AssemblyDependencies(_report.Model, assembly).OrderBy(a => a).ToList();
                bool cyclic = _report.AssemblyCycles.Any(c => c.Contains(assembly));
                Label line = Text($"{assembly} → {(deps.Count == 0 ? "nothing" : string.Join(", ", deps))}", cyclic ? "cm-loop" : "cm-insp-issue__text");
                _inspector.Add(line);
            }

            Section("Most issues");
            foreach (TypeNode t in _report.Model.Types.OrderByDescending(t => _report.IssuesFor(t.Id).Count).Take(5))
                OverviewRow(t, $"{_report.IssuesFor(t.Id).Count} issues");

            Section("Most dependencies (Ce)");
            foreach (TypeNode t in _report.Model.Types.OrderByDescending(t => _report.Metrics[t.Id].Ce).Take(5))
                OverviewRow(t, $"uses {_report.Metrics[t.Id].Ce}");

            Section("Most depended on (Ca)");
            foreach (TypeNode t in _report.Model.Types.OrderByDescending(t => _report.Metrics[t.Id].Ca).Take(5))
                OverviewRow(t, $"used by {_report.Metrics[t.Id].Ca}");
        }

        private void OverviewRow(TypeNode type, string detail)
        {
            var row = new VisualElement();
            row.AddToClassList("cm-dep-row");
            row.Add(Text(type.Name, "cm-dep-name"));
            row.Add(Text(detail, "cm-dep-kind"));
            string id = type.Id;
            row.RegisterCallback<ClickEvent>(_ => Select(id, centre: true, clearIssue: true));
            _inspector.Add(row);
        }

        // ---------------------------------------------------------------- helpers

        private void Section(string title) => _inspector.Add(Text(title, "cm-insp-section"));

        private static VisualElement Metric(string value, string label, bool bad)
        {
            var metric = new VisualElement();
            metric.AddToClassList("cm-metric");
            metric.EnableInClassList("cm-metric--bad", bad);
            metric.Add(Text(value, "cm-metric__value"));
            metric.Add(Text(label, "cm-metric__label"));
            return metric;
        }

        private static Label Chip(string text, Color color)
        {
            Label chip = Text(text, "cm-chip");
            chip.style.backgroundColor = color;
            return chip;
        }

        private static Label Text(string text, string className, string name = null)
        {
            var label = new Label(text);
            if (name != null) label.name = name;
            label.AddToClassList(className);
            return label;
        }
    }
}
