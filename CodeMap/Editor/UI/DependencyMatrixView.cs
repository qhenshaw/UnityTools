using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// A dependency structure matrix (DSM): row X, column Y shows how many times X uses Y. Rows are in layer order,
    /// so in a clean architecture every mark sits above the diagonal (users above, dependencies right);
    /// marks below it are dependencies that point back "up" the layers, and red cells are part of a cycle. Scales to far more types than a graph does.
    /// </summary>
    public class DependencyMatrixView : VisualElement
    {
        private const float CellSize = 24f;

        public event Action<string> TypeSelected;

        private readonly ScrollView _scroll;
        private AnalysisReport _report;
        private List<string> _order = new List<string>();
        private string _selected;
        private readonly List<VisualElement> _rowElements = new List<VisualElement>();

        public DependencyMatrixView()
        {
            AddToClassList("cm-matrix");
            _scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
            _scroll.AddToClassList("cm-matrix__scroll");
            Add(_scroll);
        }

        public void SetGraph(AnalysisReport report, ICollection<string> visible)
        {
            _report = report;
            CodeModel model = report.Model;
            Dictionary<string, Vector2> positions = GraphLayout.Layout(model, visible, out Dictionary<string, int> rows);
            _order = visible.OrderBy(id => rows[id]).ThenBy(id => positions[id].x).ToList();
            var index = new Dictionary<string, int>();
            for (int i = 0; i < _order.Count; i++) index[_order[i]] = i;
            List<string> assemblies = model.Assemblies.OrderBy(a => a).ToList();

            _scroll.Clear();
            _rowElements.Clear();

            var header = new VisualElement();
            header.AddToClassList("cm-matrix__row");
            var corner = new Label("uses →") { tooltip = "Row uses column. Marks below the diagonal point up the layers." };
            corner.AddToClassList("cm-matrix__corner");
            header.Add(corner);
            for (int i = 0; i < _order.Count; i++)
            {
                var col = new Label((i + 1).ToString()) { tooltip = model.Find(_order[i]).Name };
                col.AddToClassList("cm-matrix__colhead");
                col.style.borderBottomColor = CodeMapColors.ForAssembly(assemblies.IndexOf(model.Find(_order[i]).Assembly));
                header.Add(col);
            }
            _scroll.Add(header);

            for (int r = 0; r < _order.Count; r++)
            {
                string rowId = _order[r];
                TypeNode rowType = model.Find(rowId);
                var row = new VisualElement { userData = rowId };
                row.AddToClassList("cm-matrix__row");

                var label = new Label($"{r + 1,2}  {rowType.Name}");
                label.AddToClassList("cm-matrix__rowhead");
                label.style.borderLeftColor = CodeMapColors.ForAssembly(assemblies.IndexOf(rowType.Assembly));
                label.RegisterCallback<ClickEvent>(_ => Select(rowId));
                row.Add(label);

                Dictionary<string, List<DependencyEdge>> byTarget = model.Outgoing(rowId)
                    .Where(e => index.ContainsKey(e.To))
                    .GroupBy(e => e.To)
                    .ToDictionary(g => g.Key, g => g.ToList());

                for (int c = 0; c < _order.Count; c++)
                {
                    string colId = _order[c];
                    var cell = new Label();
                    cell.AddToClassList("cm-matrix__cell");
                    if (r == c)
                    {
                        cell.AddToClassList("cm-matrix__cell--diagonal");
                    }
                    else if (byTarget.TryGetValue(colId, out List<DependencyEdge> edges))
                    {
                        int count = edges.Sum(e => e.Count);
                        cell.text = count.ToString();
                        cell.AddToClassList("cm-matrix__cell--used");
                        if (c < r) cell.AddToClassList("cm-matrix__cell--upward");
                        if (report.IsCycleEdge(rowId, colId)) cell.AddToClassList("cm-matrix__cell--cycle");
                        cell.tooltip = $"{rowType.Name} → {model.Find(colId).Name}\n" +
                                       string.Join("\n", edges.Select(e => $"{e.Kind} ×{e.Count}"));
                    }
                    cell.RegisterCallback<ClickEvent>(_ => Select(rowId));
                    row.Add(cell);
                }
                _rowElements.Add(row);
                _scroll.Add(row);
            }
            ApplySelection();
        }

        public void SetSelection(string id)
        {
            _selected = id;
            ApplySelection();
        }

        private void Select(string id)
        {
            SetSelection(id);
            TypeSelected?.Invoke(id);
        }

        private void ApplySelection()
        {
            int selectedIndex = _order.IndexOf(_selected);
            for (int r = 0; r < _rowElements.Count; r++)
            {
                VisualElement row = _rowElements[r];
                row.EnableInClassList("cm-matrix__row--selected", r == selectedIndex);
                // Highlight the selected type's column too, so "who uses it" reads straight down.
                for (int c = 1; c < row.childCount; c++)
                    row[c].EnableInClassList("cm-matrix__cell--selected-col", c - 1 == selectedIndex);
            }
        }
    }
}
