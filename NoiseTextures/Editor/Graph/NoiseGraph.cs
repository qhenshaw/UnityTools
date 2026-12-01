using System;
using System.Collections.Generic;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>Something the preview can show: a Preview node with an image wired in, or an Output.</summary>
    internal struct NoisePreviewTarget
    {
        /// <summary>The Preview or Output node whose image is shown.</summary>
        public NoiseGraphNode Node;
        /// <summary>The Output whose size and layout it's evaluated for: itself, or for a Preview node the graph's first Output.</summary>
        public OutputNode Output;
        public string Label;
    }

    /// <summary>
    /// Noise authored as a node graph in Graph Toolkit's window, saved as a .noisegraph file. A preview panel inside
    /// the graph window shows the result as the graph is edited; each Output node bakes a texture next to the graph.
    /// A graph with Output variables can be used as a subgraph in other noise graphs.
    /// </summary>
    [Graph(AssetExtension, GraphOptions.SupportsSubgraphs)]
    [Serializable]
    internal class NoiseGraph : Graph
    {
        public const string AssetExtension = "noisegraph";

        /// <summary>Raised after any edit, with the graph as it is in the window (saved or not).</summary>
        internal static event Action<NoiseGraph> Changed;

        /// <summary>Asks which template to start from (or a blank graph), then names the new graph in the Project window.</summary>
        [MenuItem("Assets/Create/Noise Graph", false)]
        static void CreateAssetFile() => NoiseGraphTemplateWindow.Open();

        /// <summary>Every Output node, in the order they were added.</summary>
        internal List<OutputNode> Outputs()
        {
            var outputs = new List<OutputNode>();
            foreach (INode node in GetNodes())
                if (node is OutputNode output) outputs.Add(output);
            return outputs;
        }

        /// <summary>The graph's first Output node, or null when it has none.</summary>
        internal OutputNode FindOutput()
        {
            foreach (INode node in GetNodes())
                if (node is OutputNode output) return output;
            return null;
        }

        /// <summary>
        /// Everything the preview can show: Preview nodes with something wired in first (so adding one takes over the
        /// preview, as it always has), then each Output.
        /// </summary>
        internal List<NoisePreviewTarget> PreviewTargets()
        {
            var targets = new List<NoisePreviewTarget>();
            OutputNode first = FindOutput();
            int previews = 0;
            foreach (INode node in GetNodes())
            {
                if (node is not PreviewNode preview || !preview.HasInput) continue;
                previews++;
                string label = preview.Label;
                targets.Add(new NoisePreviewTarget { Node = preview, Output = first, Label = label.Length > 0 ? label : $"Preview {previews}" });
            }
            List<OutputNode> outputs = Outputs();
            foreach (OutputNode output in outputs)
            {
                string suffix = output.Suffix;
                targets.Add(new NoisePreviewTarget { Node = output, Output = output, Label = suffix.Length > 0 ? "Output: " + suffix : "Output" });
            }
            return targets;
        }

        /// <summary>A graph with Output variables is meant to be used inside other graphs, so it needs no Output node of its own.</summary>
        internal bool IsSubgraph
        {
            get
            {
                foreach (IVariable variable in GetVariables())
                    if (variable.VariableKind == VariableKind.Output) return true;
                return false;
            }
        }

        /// <summary>
        /// A number that changes whenever anything that affects the result does: nodes, wires, settings, options,
        /// variables and the contents of subgraphs (not node positions). The preview polls it, so it still updates if
        /// an edit doesn't raise <see cref="Changed"/>.
        /// </summary>
        internal int StateHash()
        {
            var hash = new Hash128();
            AppendState(ref hash, this, 0);
            return hash.GetHashCode();
        }

        static void AppendState(ref Hash128 hash, Graph graph, int depth)
        {
            var nodes = new List<INode>(graph.GetNodes());
            hash.Append(nodes.Count);
            foreach (INode node in nodes)
            {
                hash.Append(node.GetType().FullName);
                foreach (INodeOption option in node.NodeOptions)
                {
                    hash.Append(option.Name);
                    GraphValues.Append(ref hash, GraphValues.Of(option));
                }
                foreach (IPort port in node.GetInputPorts())
                {
                    hash.Append(port.Name);
                    if (port.IsConnected)
                    {
                        IPort source = port.FirstConnectedPort;
                        hash.Append(nodes.IndexOf(source.GetNode()));
                        hash.Append(source.Name);
                    }
                    else
                    {
                        GraphValues.Append(ref hash, GraphValues.Of(port));
                    }
                }
                switch (node)
                {
                    case IConstantNode constant:
                        GraphValues.Append(ref hash, GraphValues.Of(constant));
                        break;
                    case IVariableNode variable:
                        hash.Append(variable.Variable.Name);
                        hash.Append((int)variable.Variable.VariableKind);
                        GraphValues.Append(ref hash, GraphValues.Of(variable.Variable));
                        break;
                    case ISubgraphNode subgraph when depth < NoiseGraphEvaluator.MaxSubgraphDepth:
                        Graph inner = subgraph.GetSubgraph();
                        if (inner != null) AppendState(ref hash, inner, depth + 1);
                        break;
                }
            }
        }

        /// <summary>Things that stop the graph baking: no Output, two Outputs baking to the same file, a texture Unity can't import.</summary>
        internal void Errors(List<string> errors)
        {
            List<OutputNode> outputs = Outputs();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OutputNode output in outputs)
            {
                if (!names.Add(output.Suffix))
                {
                    errors.Add(output.Suffix.Length > 0
                        ? $"Two Outputs have the Suffix \"{output.Suffix}\", so they'd bake to the same file. Give each its own."
                        : "Two Outputs have no Suffix, so they'd bake to the same file. Give each its own.");
                    break;
                }
            }
            foreach (OutputNode output in outputs)
            {
                int before = errors.Count;
                output.LayoutErrors(errors);
                Prefix(errors, before, output, outputs.Count);
            }
        }

        /// <summary>Things that will bake but probably aren't what was meant.</summary>
        internal void Warnings(List<string> warnings)
        {
            List<OutputNode> outputs = Outputs();
            if (outputs.Count == 0 && !IsSubgraph) warnings.Add("The graph has no Output node, so there's nothing to bake.");
            foreach (OutputNode output in outputs)
            {
                int before = warnings.Count;
                output.LayoutWarnings(warnings);
                Prefix(warnings, before, output, outputs.Count);
            }
        }

        /// <summary>With more than one Output, says which one each message is about.</summary>
        static void Prefix(List<string> messages, int from, OutputNode output, int outputCount)
        {
            if (outputCount < 2) return;
            string name = output.Suffix.Length > 0 ? output.Suffix : "(no suffix)";
            for (int i = from; i < messages.Count; i++) messages[i] = $"Output {name}: {messages[i]}";
        }

        /// <summary>Every problem worth showing while the graph is edited, errors first.</summary>
        internal void Validate(List<string> problems)
        {
            Errors(problems);
            Warnings(problems);
        }

        public override void OnGraphChanged(GraphLogger graphLogger)
        {
            // Problems with one Output's size and grid are marked on that node; the rest are about the graph.
            List<OutputNode> outputs = Outputs();
            var messages = new List<string>();
            foreach (OutputNode output in outputs)
            {
                messages.Clear();
                output.LayoutErrors(messages);
                foreach (string message in messages) graphLogger.LogError(message, output);
                messages.Clear();
                output.LayoutWarnings(messages);
                foreach (string message in messages) graphLogger.LogWarning(message, output);
            }
            messages.Clear();
            Errors(messages);
            // The size problems above are in this list too, after the one about Outputs sharing a file.
            if (messages.Count > 0 && messages[0].StartsWith("Two Outputs", StringComparison.Ordinal)) graphLogger.LogError(messages[0]);
            if (outputs.Count == 0 && !IsSubgraph) graphLogger.LogWarning("The graph has no Output node, so there's nothing to bake.");
            Changed?.Invoke(this);
        }
    }
}
