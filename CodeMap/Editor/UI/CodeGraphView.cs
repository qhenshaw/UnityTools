using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>How graph nodes are coloured.</summary>
    public enum NodeColorMode
    {
        Assembly,
        Kind,
        Issues,
        Instability,
    }

    /// <summary>
    /// A pannable, zoomable dependency graph. Nodes are VisualElements; edges are drawn with Painter2D on a layer under
    /// them. Drag the background (or middle/right drag anywhere) to pan, scroll to zoom, drag a node to move it, click a node to select it.
    /// </summary>
    public class CodeGraphView : VisualElement
    {
        public event Action<string> NodeSelected;

        private readonly VisualElement _content;
        private readonly VisualElement _edgeLayer;
        private readonly Label _emptyLabel;
        private readonly Dictionary<string, VisualElement> _nodes = new Dictionary<string, VisualElement>();
        private Dictionary<string, Vector2> _positions = new Dictionary<string, Vector2>();
        private Dictionary<string, int> _rows = new Dictionary<string, int>();

        private AnalysisReport _report;
        private HashSet<string> _visible = new HashSet<string>();
        private HashSet<DependencyKind> _edgeKinds = new HashSet<DependencyKind>((DependencyKind[])Enum.GetValues(typeof(DependencyKind)));
        private string _selected;
        private CodeIssue _highlightIssue;
        private string _search = "";
        private NodeColorMode _colorMode;
        private List<string> _assemblies = new List<string>();

        private Vector2 _offset = new Vector2(40, 40);
        private float _zoom = 1f;
        private bool _panning;
        private Vector2 _pointerStart;
        private Vector2 _offsetStart;
        private string _dragNode;
        private Vector2 _dragNodeStart;
        private bool _moved;
        private bool _frameOnLayout;

        public CodeGraphView()
        {
            AddToClassList("cm-graph");
            focusable = true;

            _content = new VisualElement { pickingMode = PickingMode.Ignore };
            _content.AddToClassList("cm-graph__content");
            _content.style.transformOrigin = new TransformOrigin(0, 0, 0);
            Add(_content);

            _edgeLayer = new VisualElement { pickingMode = PickingMode.Ignore };
            _edgeLayer.AddToClassList("cm-graph__edges");
            _edgeLayer.generateVisualContent += DrawEdges;
            _content.Add(_edgeLayer);

            _emptyLabel = new Label("Nothing to show. Clear the search or turn off Focus.");
            _emptyLabel.AddToClassList("cm-graph__empty");
            Add(_emptyLabel);

            var legend = new Label("Drag empty space or middle-drag to pan · scroll to zoom · F to frame · arrows point to dependencies");
            legend.AddToClassList("cm-graph__hint");
            legend.pickingMode = PickingMode.Ignore;
            Add(legend);

            Legend = new GraphLegend();
            Add(Legend);

            RegisterCallback<PointerDownEvent>(OnBackgroundDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            RegisterCallback<DetachFromPanelEvent>(_ => EndDrag());
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode != KeyCode.F) return;
                FrameAll();
                e.StopPropagation();
            });
            RegisterCallback<GeometryChangedEvent>(_ =>
            {
                if (!_frameOnLayout || layout.width <= 0) return;
                _frameOnLayout = false;
                FrameAll();
            });
        }

        /// <summary>The key in the top-left corner.</summary>
        public GraphLegend Legend { get; }

        public NodeColorMode ColorMode
        {
            get => _colorMode;
            set
            {
                _colorMode = value;
                Legend.SetNodeKey(_colorMode, _report);
                RefreshNodeStyles();
            }
        }

        public void SetEdgeKinds(IEnumerable<DependencyKind> kinds)
        {
            _edgeKinds = new HashSet<DependencyKind>(kinds);
            _edgeLayer.MarkDirtyRepaint();
        }

        /// <summary>Shows these types from the report, laid out from scratch.</summary>
        public void SetGraph(AnalysisReport report, ICollection<string> visible)
        {
            EndDrag();
            _report = report;
            _assemblies = report.Model.Assemblies.OrderBy(a => a).ToList();
            _visible = new HashSet<string>(visible);
            Legend.SetNodeKey(_colorMode, report);
            _positions = GraphLayout.Layout(report.Model, _visible, out _rows);

            foreach (VisualElement node in _nodes.Values) node.RemoveFromHierarchy();
            _nodes.Clear();
            foreach (string id in _visible)
            {
                VisualElement node = CreateNode(report.Model.Find(id));
                _nodes[id] = node;
                _content.Add(node);
                Place(id);
            }

            Vector2 size = _positions.Count == 0 ? Vector2.zero : new Vector2(
                _positions.Values.Max(p => p.x) + GraphLayout.NodeWidth + 200,
                _positions.Values.Max(p => p.y) + GraphLayout.NodeHeight + 200);
            _content.style.width = _edgeLayer.style.width = size.x;
            _content.style.height = _edgeLayer.style.height = size.y;
            _emptyLabel.style.display = _visible.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;

            RefreshNodeStyles();
            if (layout.width > 0) FrameAll();
            else _frameOnLayout = true;
        }

        public void SetSelection(string id, bool centre = false)
        {
            _selected = id;
            RefreshNodeStyles();
            if (centre && id != null && _positions.TryGetValue(id, out Vector2 p))
            {
                _offset = new Vector2(layout.width * 0.5f, layout.height * 0.5f) - (p + new Vector2(GraphLayout.NodeWidth, GraphLayout.NodeHeight) * 0.5f) * _zoom;
                ApplyTransform();
            }
        }

        public void SetHighlightIssue(CodeIssue issue)
        {
            _highlightIssue = issue;
            RefreshNodeStyles();
        }

        public void SetSearch(string search)
        {
            _search = search ?? "";
            RefreshNodeStyles();
        }

        /// <summary>Zooms and pans so the visible nodes fit, down to a readable minimum zoom.</summary>
        public void FrameAll()
        {
            if (_positions.Count == 0 || layout.width <= 0) return;
            float minX = _positions.Values.Min(p => p.x), minY = _positions.Values.Min(p => p.y);
            float maxX = _positions.Values.Max(p => p.x) + GraphLayout.NodeWidth, maxY = _positions.Values.Max(p => p.y) + GraphLayout.NodeHeight;
            const float margin = 40f;
            // Never zoom out so far that names can't be read; a graph that doesn't fit starts at the top and pans.
            _zoom = Mathf.Clamp(Mathf.Min((layout.width - margin * 2) / (maxX - minX), (layout.height - margin * 2) / (maxY - minY)), 0.6f, 1.25f);
            _offset = new Vector2(
                (layout.width - (maxX - minX) * _zoom) * 0.5f - minX * _zoom,
                Mathf.Max(margin, (layout.height - (maxY - minY) * _zoom) * 0.5f) - minY * _zoom);
            ApplyTransform();
        }

        private VisualElement CreateNode(TypeNode type)
        {
            var node = new VisualElement { userData = type.Id, tooltip = type.FullName };
            node.AddToClassList("cm-node");
            if (type.IsAbstraction) node.AddToClassList("cm-node--abstract");

            var stripe = new VisualElement { name = "stripe", pickingMode = PickingMode.Ignore };
            stripe.AddToClassList("cm-node__stripe");
            node.Add(stripe);

            var body = new VisualElement { pickingMode = PickingMode.Ignore };
            body.AddToClassList("cm-node__body");
            var title = new Label(type.Name) { pickingMode = PickingMode.Ignore };
            title.AddToClassList("cm-node__title");
            body.Add(title);
            string sub = type.Kind == TypeKind.Interface ? $"interface · {type.InterfaceMembers} members" : $"{KindLabel(type.Kind)} · {type.Lines} lines";
            var subtitle = new Label(sub) { pickingMode = PickingMode.Ignore };
            subtitle.AddToClassList("cm-node__subtitle");
            body.Add(subtitle);
            node.Add(body);

            // One colour-coded count per severity (errors, warnings, info), so a type with a few info notes doesn't
            // look as bad as one with errors.
            VisualElement badges = SeverityBadges(_report, type.Id, "cm-node__badge");
            if (badges.childCount > 0)
            {
                badges.AddToClassList("cm-node__badges");
                node.Add(badges);
                body.style.paddingRight = 6 + badges.childCount * 19;
            }

            node.RegisterCallback<PointerDownEvent>(e =>
            {
                // Middle and right drag pan even over a node; only the left button moves nodes.
                if (e.button != 0 || e.altKey) return;
                _panning = false;
                _dragNode = type.Id;
                _dragNodeStart = _positions[type.Id];
                _pointerStart = e.position;
                _moved = false;
                this.CapturePointer(e.pointerId);
                Focus();
                SelectNode(type.Id);
                e.StopPropagation();
            });
            return node;
        }

        /// <summary>A row of circles, one per severity that has issues on the type, each showing its count.</summary>
        internal static VisualElement SeverityBadges(AnalysisReport report, string typeId, string badgeClass)
        {
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.style.flexDirection = FlexDirection.Row;
            IReadOnlyList<CodeIssue> issues = report.IssuesFor(typeId);
            foreach (IssueSeverity severity in new[] { IssueSeverity.Error, IssueSeverity.Warning, IssueSeverity.Info })
            {
                int count = issues.Count(i => i.Severity == severity);
                if (count == 0) continue;
                var badge = new Label(count.ToString()) { pickingMode = PickingMode.Ignore, tooltip = $"{count} {severity.ToString().ToLowerInvariant()}" };
                badge.AddToClassList(badgeClass);
                badge.style.backgroundColor = CodeMapColors.ForSeverity(severity);
                row.Add(badge);
            }
            return row;
        }

        internal static string KindLabel(TypeKind kind) => kind switch
        {
            TypeKind.MonoBehaviour => "MonoBehaviour",
            TypeKind.ScriptableObject => "ScriptableObject",
            TypeKind.AbstractClass => "abstract class",
            TypeKind.StaticClass => "static class",
            TypeKind.Interface => "interface",
            TypeKind.Struct => "struct",
            TypeKind.Enum => "enum",
            _ => "class",
        };

        private void SelectNode(string id)
        {
            SetSelection(id);
            NodeSelected?.Invoke(id);
        }

        private void Place(string id)
        {
            Vector2 p = _positions[id];
            _nodes[id].style.left = p.x;
            _nodes[id].style.top = p.y;
        }

        private void ApplyTransform()
        {
            _content.style.translate = new Translate(_offset.x, _offset.y);
            _content.style.scale = new Scale(new Vector3(_zoom, _zoom, 1));
        }

        private void OnBackgroundDown(PointerDownEvent e)
        {
            // Left drag on empty space, or middle, right or Alt+left drag anywhere, pans.
            if (e.button < 0 || e.button > 2) return;
            _dragNode = null;
            _panning = true;
            _moved = false;
            _pointerStart = e.position;
            _offsetStart = _offset;
            this.CapturePointer(e.pointerId);
            Focus();
        }

        private void OnPointerMove(PointerMoveEvent e)
        {
            if (!this.HasPointerCapture(e.pointerId)) return;
            Vector2 delta = (Vector2)e.position - _pointerStart;
            if (delta.sqrMagnitude > 9f) _moved = true;
            if (_dragNode != null && _nodes.ContainsKey(_dragNode))
            {
                _positions[_dragNode] = _dragNodeStart + delta / _zoom;
                Place(_dragNode);
                _edgeLayer.MarkDirtyRepaint();
            }
            else if (_panning)
            {
                _offset = _offsetStart + delta;
                ApplyTransform();
            }
        }

        private void OnPointerUp(PointerUpEvent e)
        {
            bool captured = this.HasPointerCapture(e.pointerId);
            if (captured) this.ReleasePointer(e.pointerId);
            if (captured && _panning && !_moved && e.button == 0 && !e.altKey) SelectNode(null);
            EndDrag();
        }

        /// <summary>
        /// Forgets any pan or node drag. Also runs when capture is lost (the window rebuilt the graph, or focus moved),
        /// so a drag can never carry over to the next button press.
        /// </summary>
        private void EndDrag()
        {
            _panning = false;
            _dragNode = null;
        }

        private void OnWheel(WheelEvent e)
        {
            Vector2 mouse = this.WorldToLocal(e.mousePosition);
            float newZoom = Mathf.Clamp(_zoom * (e.delta.y > 0 ? 0.9f : 1.1f), 0.2f, 2.5f);
            _offset = mouse - (mouse - _offset) * (newZoom / _zoom);
            _zoom = newZoom;
            ApplyTransform();
            e.StopPropagation();
        }

        /// <summary>Re-applies selection, search, issue highlight and colour mode classes to every node.</summary>
        private void RefreshNodeStyles()
        {
            if (_report == null) return;
            HashSet<string> related = RelatedToSelection();
            HashSet<string> issueTypes = _highlightIssue != null ? new HashSet<string>(_highlightIssue.TypeIds) : null;
            foreach (KeyValuePair<string, VisualElement> kv in _nodes)
            {
                TypeNode type = _report.Model.Find(kv.Key);
                VisualElement node = kv.Value;
                bool matches = _search.Length == 0 || type.Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
                bool dim = !matches || (issueTypes != null ? !issueTypes.Contains(kv.Key) : related != null && !related.Contains(kv.Key));
                node.EnableInClassList("cm-node--selected", kv.Key == _selected);
                node.EnableInClassList("cm-node--dim", dim);
                node.EnableInClassList("cm-node--highlight", issueTypes != null && issueTypes.Contains(kv.Key));
                node.EnableInClassList("cm-node--cycle", _report.TypeCycles.Any(c => c.Contains(kv.Key)));
                node.Q("stripe").style.backgroundColor = NodeColor(type);
            }
            _edgeLayer.MarkDirtyRepaint();
        }

        private Color NodeColor(TypeNode type) => _colorMode switch
        {
            NodeColorMode.Kind => CodeMapColors.ForKind(type.Kind),
            NodeColorMode.Issues => CodeMapColors.ForSeverity(_report.WorstSeverity(type.Id)),
            NodeColorMode.Instability => CodeMapColors.ForInstability(_report.Metrics[type.Id].Instability),
            _ => CodeMapColors.ForAssembly(_assemblies.IndexOf(type.Assembly)),
        };

        private HashSet<string> RelatedToSelection()
        {
            if (_selected == null || _report == null) return null;
            var set = new HashSet<string> { _selected };
            set.UnionWith(_report.Model.DependenciesOf(_selected));
            set.UnionWith(_report.Model.DependentsOf(_selected));
            return set;
        }

        private void DrawEdges(MeshGenerationContext mgc)
        {
            if (_report == null) return;
            Painter2D painter = mgc.painter2D;
            HashSet<(string, string)> issueEdges = _highlightIssue != null ? new HashSet<(string, string)>(_highlightIssue.Edges) : null;

            // Merge parallel edges (a field and a method call to the same type) into one arrow with the strongest kind.
            IEnumerable<IGrouping<(string From, string To), DependencyEdge>> pairs = _report.Model.Edges
                .Where(e => _visible.Contains(e.From) && _visible.Contains(e.To) && e.From != e.To && _edgeKinds.Contains(e.Kind))
                .GroupBy(e => (e.From, e.To));

            // Dim edges first so highlighted ones draw on top.
            var ordered = pairs.Select(g => (g.Key.From, g.Key.To, Kind: g.Min(e => e.Kind), Count: g.Sum(e => e.Count)))
                .Select(e => (edge: e, style: EdgeStyle(e.From, e.To, issueEdges)))
                .OrderBy(x => x.style.order);

            foreach (var x in ordered)
                DrawEdge(painter, x.edge.From, x.edge.To, x.edge.Kind, x.style.color, x.style.width);
        }

        private (Color color, float width, int order) EdgeStyle(string from, string to, HashSet<(string, string)> issueEdges)
        {
            bool cycle = _report.IsCycleEdge(from, to);
            if (issueEdges != null)
                return issueEdges.Contains((from, to)) ? (CodeMapColors.Highlight, 2.5f, 3) : (CodeMapColors.EdgeDim, 1f, 0);
            if (_selected != null)
            {
                if (from == _selected) return (cycle ? CodeMapColors.Error : CodeMapColors.Outgoing, 2f, 2);
                if (to == _selected) return (cycle ? CodeMapColors.Error : CodeMapColors.Incoming, 2f, 2);
                return (CodeMapColors.EdgeDim, 1f, 0);
            }
            return cycle ? (new Color(CodeMapColors.Error.r, CodeMapColors.Error.g, CodeMapColors.Error.b, 0.75f), 1.5f, 1) : (CodeMapColors.Edge, 1f, 0);
        }

        private void DrawEdge(Painter2D painter, string from, string to, DependencyKind kind, Color color, float width)
        {
            Vector2 a = _positions[from], b = _positions[to];
            bool upward = _rows.TryGetValue(from, out int ra) && _rows.TryGetValue(to, out int rb) && rb <= ra;
            Vector2 start, end, c1, c2;
            if (!upward)
            {
                start = a + new Vector2(GraphLayout.NodeWidth * 0.5f, GraphLayout.NodeHeight);
                end = b + new Vector2(GraphLayout.NodeWidth * 0.5f, 0);
                float bend = Mathf.Max(30f, (end.y - start.y) * 0.5f);
                c1 = start + new Vector2(0, bend);
                c2 = end - new Vector2(0, bend);
            }
            else
            {
                // Edges that go up (or sideways) close a loop: route them out of the side so they stand out.
                bool right = b.x >= a.x;
                float side = right ? GraphLayout.NodeWidth : 0f;
                start = a + new Vector2(side, GraphLayout.NodeHeight * 0.65f);
                end = b + new Vector2(right ? 0f : GraphLayout.NodeWidth, GraphLayout.NodeHeight * 0.35f);
                float bulge = 60f + Mathf.Abs(a.y - b.y) * 0.2f;
                c1 = start + new Vector2(right ? bulge : -bulge, 0);
                c2 = end + new Vector2(right ? -bulge : bulge, 0);
            }

            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineCap = LineCap.Round;
            bool dashed = kind == DependencyKind.ComponentLookup || kind == DependencyKind.StaticAccess;
            if (dashed)
            {
                // Painter2D has no dash pattern; sample the curve and stroke every other piece.
                const int pieces = 28;
                Vector2 prev = start;
                for (int i = 1; i <= pieces; i++)
                {
                    Vector2 p = Bezier(start, c1, c2, end, i / (float)pieces);
                    if (i % 2 == 1)
                    {
                        painter.BeginPath();
                        painter.MoveTo(prev);
                        painter.LineTo(p);
                        painter.Stroke();
                    }
                    prev = p;
                }
            }
            else
            {
                painter.BeginPath();
                painter.MoveTo(start);
                painter.BezierCurveTo(c1, c2, end);
                painter.Stroke();
            }

            // Arrowhead, pointing along the curve's last tangent. Hollow for inheritance (UML style).
            Vector2 dir = (end - c2).normalized;
            if (dir == Vector2.zero) dir = Vector2.up;
            Vector2 normal = new Vector2(-dir.y, dir.x);
            float size = 6f + width;
            Vector2 tip = end, left = end - dir * size * 1.4f + normal * size * 0.7f, rightPt = end - dir * size * 1.4f - normal * size * 0.7f;
            painter.BeginPath();
            painter.MoveTo(tip);
            painter.LineTo(left);
            painter.LineTo(rightPt);
            painter.ClosePath();
            if (kind == DependencyKind.Inherits || kind == DependencyKind.Implements)
            {
                painter.lineWidth = 1.5f;
                painter.Stroke();
            }
            else
            {
                painter.fillColor = color;
                painter.Fill();
            }
        }

        private static Vector2 Bezier(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
        {
            float u = 1 - t;
            return u * u * u * p0 + 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t * p3;
        }
    }
}
