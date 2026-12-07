using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// A layered (Sugiyama-style) layout: types that depend on others sit above them, so dependencies point down and
    /// the few arrows that point up are the ones that close a loop. Cycles are broken with a depth-first search first,
    /// rows come from the longest path, and a few barycentre sweeps reduce crossings.
    /// </summary>
    public static class GraphLayout
    {
        public const float NodeWidth = 170f;
        public const float NodeHeight = 46f;
        public const float ColumnGap = 26f;
        public const float RowGap = 64f;

        /// <summary>Top-left position of every node, plus the row each node landed on (0 is the top).</summary>
        public static Dictionary<string, Vector2> Layout(CodeModel model, ICollection<string> nodes, out Dictionary<string, int> rows)
        {
            var set = new HashSet<string>(nodes);
            Dictionary<string, List<string>> succ = set.ToDictionary(n => n, n => model.DependenciesOf(n).Where(set.Contains).ToList());

            // 1. Break cycles: drop edges that point back to a node still on the DFS stack. Start from the types with
            // the fewest dependents so the "top" of the graph stays on top.
            var acyclic = set.ToDictionary(n => n, n => new List<string>());
            var state = new Dictionary<string, int>(); // 1 = on stack, 2 = done
            IEnumerable<string> starts = set.OrderBy(n => model.DependentsOf(n).Count(set.Contains)).ThenBy(n => n);
            foreach (string start in starts)
            {
                if (state.ContainsKey(start)) continue;
                var stack = new Stack<(string node, int child)>();
                stack.Push((start, 0));
                state[start] = 1;
                while (stack.Count > 0)
                {
                    (string node, int child) = stack.Pop();
                    List<string> children = succ[node];
                    if (child < children.Count)
                    {
                        stack.Push((node, child + 1));
                        string next = children[child];
                        if (state.TryGetValue(next, out int s))
                        {
                            if (s == 2) acyclic[node].Add(next); // 1 = back edge, dropped
                        }
                        else
                        {
                            acyclic[node].Add(next);
                            state[next] = 1;
                            stack.Push((next, 0));
                        }
                    }
                    else
                    {
                        state[node] = 2;
                    }
                }
            }

            // 2. Longest path from the bottom: a node sits one row above the deepest thing it depends on.
            var height = new Dictionary<string, int>();
            int Height(string n)
            {
                if (height.TryGetValue(n, out int h)) return h;
                height[n] = 0; // guards against anything the DFS missed
                h = acyclic[n].Count == 0 ? 0 : acyclic[n].Max(Height) + 1;
                height[n] = h;
                return h;
            }
            foreach (string n in set) Height(n);
            int maxHeight = height.Count == 0 ? 0 : height.Values.Max();
            rows = set.ToDictionary(n => n, n => maxHeight - height[n]);

            // 3. Order each row: by assembly first, then barycentre sweeps against the neighbouring rows.
            var layers = new List<List<string>>();
            for (int r = 0; r <= maxHeight; r++) layers.Add(new List<string>());
            foreach (string n in set.OrderBy(n => model.Find(n).Assembly).ThenBy(n => n)) layers[rows[n]].Add(n);

            Dictionary<string, List<string>> pred = set.ToDictionary(n => n, n => new List<string>());
            foreach (KeyValuePair<string, List<string>> kv in succ)
            foreach (string to in kv.Value)
                pred[to].Add(kv.Key);

            for (int sweep = 0; sweep < 4; sweep++)
            {
                bool down = sweep % 2 == 0;
                for (int i = down ? 1 : layers.Count - 2; down ? i < layers.Count : i >= 0; i += down ? 1 : -1)
                {
                    List<string> reference = layers[down ? i - 1 : i + 1];
                    var position = new Dictionary<string, int>();
                    for (int k = 0; k < reference.Count; k++) position[reference[k]] = k;
                    List<string> layer = layers[i];
                    var current = new Dictionary<string, int>();
                    for (int k = 0; k < layer.Count; k++) current[layer[k]] = k;
                    layers[i] = layer.OrderBy(n =>
                    {
                        IEnumerable<int> linked = (down ? pred[n] : succ[n]).Where(position.ContainsKey).Select(x => position[x]);
                        return linked.Any() ? linked.Average() : current[n];
                    }).ToList();
                }
            }

            // 4. Positions, each row centred on the widest.
            int widest = layers.Count == 0 ? 0 : layers.Max(l => l.Count);
            var result = new Dictionary<string, Vector2>();
            for (int r = 0; r < layers.Count; r++)
            {
                float offset = (widest - layers[r].Count) * (NodeWidth + ColumnGap) * 0.5f;
                for (int k = 0; k < layers[r].Count; k++)
                    result[layers[r][k]] = new Vector2(offset + k * (NodeWidth + ColumnGap), r * (NodeHeight + RowGap));
            }
            return result;
        }
    }
}
