using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// The collapsible key in the graph's top-left corner: drawn samples of each kind of arrow, what the node stripe
    /// colour means in the current colour mode, and the severity badges. It swallows pointer and wheel events so using
    /// it never pans or zooms the graph. Whether it is open is remembered per user.
    /// </summary>
    public class GraphLegend : VisualElement
    {
        private const string OpenPref = "UnityTools.CodeMap.LegendOpen";

        private readonly Label _toggle;
        private readonly VisualElement _body;
        private readonly VisualElement _nodeKey;
        private bool _open;

        public GraphLegend()
        {
            AddToClassList("cm-legend");
            _open = EditorPrefs.GetBool(OpenPref, true);

            _toggle = new Label();
            _toggle.AddToClassList("cm-legend__toggle");
            _toggle.RegisterCallback<ClickEvent>(_ => SetOpen(!_open));
            Add(_toggle);

            _body = new VisualElement();
            _body.AddToClassList("cm-legend__body");
            Add(_body);

            EdgeRow(CodeMapColors.Edge, false, false, "depends on");
            EdgeRow(CodeMapColors.Edge, true, false, "static access, GetComponent / Find");
            EdgeRow(CodeMapColors.Edge, false, true, "inherits / implements");
            EdgeRow(CodeMapColors.Error, false, false, "circular dependency");
            EdgeRow(CodeMapColors.Outgoing, false, false, "selected type uses");
            EdgeRow(CodeMapColors.Incoming, false, false, "uses the selected type");

            _nodeKey = new VisualElement();
            _body.Add(_nodeKey);

            _body.Add(Section("Badges"));
            var badges = Row();
            foreach ((IssueSeverity severity, string n) in new[] { (IssueSeverity.Error, "1"), (IssueSeverity.Warning, "2"), (IssueSeverity.Info, "3") })
            {
                var badge = new Label(n);
                badge.AddToClassList("cm-node__badge");
                badge.style.backgroundColor = CodeMapColors.ForSeverity(severity);
                badges.Add(badge);
            }
            badges.Add(Text("errors · warnings · info"));
            _body.Add(badges);
            var cycle = Row();
            var border = new VisualElement();
            border.AddToClassList("cm-legend__cycle");
            cycle.Add(border);
            cycle.Add(Text("red border: in a cycle"));
            _body.Add(cycle);

            // Clicks, drags and scrolling over the legend stay in the legend.
            RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
            RegisterCallback<PointerUpEvent>(e => e.StopPropagation());
            RegisterCallback<WheelEvent>(e => e.StopPropagation());

            SetOpen(_open);
        }

        /// <summary>Rebuilds the node-colour key for the current colour mode.</summary>
        public void SetNodeKey(NodeColorMode mode, AnalysisReport report)
        {
            _nodeKey.Clear();
            if (report == null) return;
            switch (mode)
            {
                case NodeColorMode.Assembly:
                {
                    _nodeKey.Add(Section("Node stripe: assembly"));
                    List<string> assemblies = report.Model.Assemblies.OrderBy(a => a).ToList();
                    const int max = 8;
                    for (int i = 0; i < Mathf.Min(max, assemblies.Count); i++) _nodeKey.Add(StripeRow(CodeMapColors.ForAssembly(i), assemblies[i]));
                    if (assemblies.Count > max) _nodeKey.Add(Text($"+{assemblies.Count - max} more (same order as the script list)"));
                    break;
                }
                case NodeColorMode.Kind:
                    _nodeKey.Add(Section("Node stripe: kind"));
                    foreach (TypeKind kind in report.Model.Types.Select(t => t.Kind).Distinct().OrderBy(k => k))
                        _nodeKey.Add(StripeRow(CodeMapColors.ForKind(kind), CodeGraphView.KindLabel(kind)));
                    break;
                case NodeColorMode.Issues:
                    _nodeKey.Add(Section("Node stripe: worst issue"));
                    _nodeKey.Add(StripeRow(CodeMapColors.Error, "error"));
                    _nodeKey.Add(StripeRow(CodeMapColors.Warning, "warning"));
                    _nodeKey.Add(StripeRow(CodeMapColors.Info, "info"));
                    _nodeKey.Add(StripeRow(CodeMapColors.Clean, "no issues"));
                    break;
                case NodeColorMode.Instability:
                {
                    _nodeKey.Add(Section("Node stripe: instability"));
                    var row = Row();
                    var gradient = new VisualElement();
                    gradient.AddToClassList("cm-legend__gradient");
                    gradient.generateVisualContent += DrawGradient;
                    row.Add(Text("stable"));
                    row.Add(gradient);
                    row.Add(Text("unstable"));
                    _nodeKey.Add(row);
                    _nodeKey.Add(Text("Stable: many types depend on it. Unstable: it depends on many."));
                    break;
                }
            }
        }

        private void SetOpen(bool open)
        {
            _open = open;
            EditorPrefs.SetBool(OpenPref, open);
            _toggle.text = (open ? "▾" : "▸") + " Legend";
            _body.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
            EnableInClassList("cm-legend--closed", !open);
        }

        private void EdgeRow(Color color, bool dashed, bool hollow, string label)
        {
            var row = Row();
            var sample = new VisualElement();
            sample.AddToClassList("cm-legend__edge");
            sample.generateVisualContent += mgc => DrawEdgeSample(mgc, color, dashed, hollow);
            row.Add(sample);
            row.Add(Text(label));
            _body.Add(row);
        }

        private static void DrawEdgeSample(MeshGenerationContext mgc, Color color, bool dashed, bool hollow)
        {
            Rect r = mgc.visualElement.contentRect;
            float y = r.height * 0.5f, tip = r.width - 1f, head = 8f;
            Painter2D p = mgc.painter2D;
            p.strokeColor = color;
            p.fillColor = color;
            p.lineWidth = 1.5f;
            float end = tip - head;
            if (dashed)
            {
                for (float x = 1f; x < end; x += 7f)
                {
                    p.BeginPath();
                    p.MoveTo(new Vector2(x, y));
                    p.LineTo(new Vector2(Mathf.Min(x + 4f, end), y));
                    p.Stroke();
                }
            }
            else
            {
                p.BeginPath();
                p.MoveTo(new Vector2(1f, y));
                p.LineTo(new Vector2(end, y));
                p.Stroke();
            }
            p.BeginPath();
            p.MoveTo(new Vector2(tip, y));
            p.LineTo(new Vector2(end, y - 4f));
            p.LineTo(new Vector2(end, y + 4f));
            p.ClosePath();
            if (hollow) p.Stroke();
            else p.Fill();
        }

        private static void DrawGradient(MeshGenerationContext mgc)
        {
            Rect r = mgc.visualElement.contentRect;
            Painter2D p = mgc.painter2D;
            const int steps = 16;
            float w = r.width / steps;
            for (int i = 0; i < steps; i++)
            {
                p.fillColor = CodeMapColors.ForInstability(i / (steps - 1f));
                p.BeginPath();
                p.MoveTo(new Vector2(i * w, 0));
                p.LineTo(new Vector2((i + 1) * w + 0.5f, 0));
                p.LineTo(new Vector2((i + 1) * w + 0.5f, r.height));
                p.LineTo(new Vector2(i * w, r.height));
                p.ClosePath();
                p.Fill();
            }
        }

        private static VisualElement StripeRow(Color color, string label)
        {
            var row = Row();
            var stripe = new VisualElement();
            stripe.AddToClassList("cm-legend__stripe");
            stripe.style.backgroundColor = color;
            row.Add(stripe);
            row.Add(Text(label));
            return row;
        }

        private static VisualElement Row()
        {
            var row = new VisualElement();
            row.AddToClassList("cm-legend__row");
            return row;
        }

        private static Label Section(string text)
        {
            var label = new Label(text);
            label.AddToClassList("cm-legend__section");
            return label;
        }

        private static Label Text(string text)
        {
            var label = new Label(text);
            label.AddToClassList("cm-legend__label");
            return label;
        }
    }
}
