using System.Collections.Generic;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>One-click edits to a whole noise graph.</summary>
    internal static class NoiseGraphActions
    {
        /// <summary>
        /// Gives every node's Seed (and Wobble Seed) a new random value. Seeds wired to a constant or variable are
        /// left alone. Returns how many changed.
        /// </summary>
        public static int RandomizeSeeds(NoiseGraph graph)
        {
            if (graph == null) return 0;
            int changed = 0;
            graph.UndoBeginRecordGraph("Randomize Noise Seeds");
            try
            {
                foreach (INode node in graph.GetNodes())
                {
                    if (node is not NoiseGraphNode) continue;
                    foreach (IPort port in node.GetInputPorts())
                    {
                        if (port.IsConnected || port.DataType != typeof(int)) continue;
                        if (port.Name != "Seed" && port.Name != "Wobble Seed") continue;
                        if (port.TrySetValue(Random.Range(0, 100000))) changed++;
                    }
                }
            }
            finally
            {
                graph.UndoEndRecordGraph();
            }
            return changed;
        }

        /// <summary>
        /// Sets every 3D Output's Columns and Rows so its volume is as deep as it is wide (64 → 8 × 8, 128 → 16 × 8).
        /// Returns false when there's nothing to change, or the Columns or Rows are wired to something.
        /// </summary>
        public static bool FitCube(NoiseGraph graph)
        {
            if (graph == null) return false;
            bool changed = false;
            graph.UndoBeginRecordGraph("Fit Noise Volume To Cube");
            try
            {
                foreach (OutputNode output in graph.Outputs())
                {
                    if (!output.CanFitCube) continue;
                    IPort columns = output.GetInputPortByName("Columns"), rows = output.GetInputPortByName("Rows");
                    if (columns == null || rows == null || columns.IsConnected || rows.IsConnected) continue;
                    (int fitColumns, int fitRows) = output.CubeGrid();
                    changed |= columns.TrySetValue(fitColumns) & rows.TrySetValue(fitRows);
                }
            }
            finally
            {
                graph.UndoEndRecordGraph();
            }
            return changed;
        }

        /// <summary>
        /// Fits each Remap node wired straight into an Output (the graph's final remap) to the darkest and brightest
        /// values of its input over the whole bake, every frame or slice, so the export spans exactly 0 to 1.
        /// An input that's one flat value is reset to 0-1, since there's nothing to stretch. Smooth Range and Dissolve
        /// are left as they are. Returns how many Remap nodes were fitted.
        /// </summary>
        public static int AutoRemap(NoiseGraph graph)
        {
            if (graph == null) return 0;

            // Each Remap with the Outputs it feeds; one feeding two Outputs is fitted to the range over both.
            var remaps = new List<RemapNode>();
            var users = new List<List<OutputNode>>();
            foreach (OutputNode output in graph.Outputs())
            {
                foreach (IPort port in output.GetInputPorts())
                {
                    if (port.DataType != typeof(NoiseField) || !port.IsConnected) continue;
                    // Only what's baked into the texture; stretching what a normal or flow map is made from would change its strength.
                    if (port.Name == OutputNode.NormalInPort || port.Name == OutputNode.FlowInPort) continue;
                    if (port.FirstConnectedPort?.GetNode() is not RemapNode remap) continue;
                    int index = remaps.IndexOf(remap);
                    if (index < 0)
                    {
                        index = remaps.Count;
                        remaps.Add(remap);
                        users.Add(new List<OutputNode>());
                    }
                    if (!users[index].Contains(output)) users[index].Add(output);
                }
            }
            if (remaps.Count == 0) return 0;

            var min = new float[remaps.Count];
            var max = new float[remaps.Count];
            for (int i = 0; i < remaps.Count; i++)
            {
                min[i] = float.MaxValue;
                max[i] = float.MinValue;
                foreach (OutputNode output in users[i])
                {
                    int depth = output.Depth;
                    for (int cell = 0; cell < depth; cell++)
                    {
                        using var evaluator = new NoiseGraphEvaluator(NoiseGraphContext.For(output, cell));
                        NativeArray<float> input = evaluator.FieldInput(remaps[i], NoiseGraphNode.InPort, 0f);
                        (float lo, float hi) = NoiseGraphEvaluator.Range(input);
                        min[i] = Mathf.Min(min[i], lo);
                        max[i] = Mathf.Max(max[i], hi);
                    }
                }
            }

            int fitted = 0;
            graph.UndoBeginRecordGraph("Auto Remap");
            try
            {
                for (int i = 0; i < remaps.Count; i++)
                {
                    IPort minPort = remaps[i].GetInputPortByName("Min"), maxPort = remaps[i].GetInputPortByName("Max");
                    if (minPort == null || maxPort == null || minPort.IsConnected || maxPort.IsConnected) continue;
                    bool flat = max[i] - min[i] <= 1e-4f;
                    if (minPort.TrySetValue(flat ? 0f : min[i]) & maxPort.TrySetValue(flat ? 1f : max[i])) fitted++;
                }
            }
            finally
            {
                graph.UndoEndRecordGraph();
            }
            return fitted;
        }
    }
}
