using System;
using System.Collections.Generic;
using System.Linq;

namespace UnityTools.CodeMap.Editor
{
    /// <summary>
    /// Finds circular dependencies with Tarjan's strongly connected components algorithm: every group of two or more
    /// nodes that can all reach each other is one cycle. Runs in O(nodes + edges).
    /// </summary>
    public static class CycleFinder
    {
        /// <summary>Groups of nodes that depend on each other in a loop, largest first. Each group is sorted.</summary>
        public static List<List<string>> FindCycles(IEnumerable<string> nodes, Func<string, IEnumerable<string>> successors)
        {
            var index = new Dictionary<string, int>();
            var lowLink = new Dictionary<string, int>();
            var onStack = new HashSet<string>();
            var stack = new Stack<string>();
            var result = new List<List<string>>();
            int next = 0;

            // Iterative, so a long dependency chain can't overflow the stack.
            foreach (string start in nodes)
            {
                if (index.ContainsKey(start)) continue;
                var work = new Stack<(string node, IEnumerator<string> children)>();
                Visit(start);
                while (work.Count > 0)
                {
                    (string node, IEnumerator<string> children) = work.Peek();
                    if (children.MoveNext())
                    {
                        string child = children.Current;
                        if (!index.ContainsKey(child))
                        {
                            Visit(child);
                        }
                        else if (onStack.Contains(child))
                        {
                            lowLink[node] = Math.Min(lowLink[node], index[child]);
                        }
                        continue;
                    }

                    work.Pop();
                    if (work.Count > 0)
                    {
                        string parent = work.Peek().node;
                        lowLink[parent] = Math.Min(lowLink[parent], lowLink[node]);
                    }
                    if (lowLink[node] != index[node]) continue;

                    var component = new List<string>();
                    string member;
                    do
                    {
                        member = stack.Pop();
                        onStack.Remove(member);
                        component.Add(member);
                    } while (member != node);
                    if (component.Count > 1)
                    {
                        component.Sort(StringComparer.Ordinal);
                        result.Add(component);
                    }
                }

                void Visit(string n)
                {
                    index[n] = lowLink[n] = next++;
                    stack.Push(n);
                    onStack.Add(n);
                    work.Push((n, (successors(n) ?? Enumerable.Empty<string>()).GetEnumerator()));
                }
            }

            result.Sort((a, b) => b.Count.CompareTo(a.Count));
            return result;
        }

        /// <summary>
        /// The shortest path from <paramref name="start"/> back to itself (A → B → A), found with a breadth-first search,
        /// or null when it isn't in a loop. The start appears at both ends.
        /// </summary>
        public static List<string> ShortestLoop(string start, Func<string, IEnumerable<string>> successors)
        {
            var parent = new Dictionary<string, string>();
            var queue = new Queue<string>();
            foreach (string next in successors(start) ?? Enumerable.Empty<string>())
            {
                if (next == start || parent.ContainsKey(next)) continue;
                parent[next] = start;
                queue.Enqueue(next);
            }
            while (queue.Count > 0)
            {
                string node = queue.Dequeue();
                foreach (string next in successors(node) ?? Enumerable.Empty<string>())
                {
                    if (next == start)
                    {
                        var path = new List<string> { start };
                        for (string n = node; n != start; n = parent[n]) path.Add(n);
                        path.Add(start);
                        path.Reverse();
                        return path;
                    }
                    if (parent.ContainsKey(next)) continue;
                    parent[next] = node;
                    queue.Enqueue(next);
                }
            }
            return null;
        }
    }
}
