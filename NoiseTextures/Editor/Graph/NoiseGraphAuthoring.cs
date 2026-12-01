using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;

[assembly: InternalsVisibleTo("UnityTools.NoiseTextures.Tests")]
[assembly: InternalsVisibleTo("UnityTools.NoiseTextures.Cli")]

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Builds and edits noise graphs from code, for tests and tools. Everything goes through Graph Toolkit's public
    /// API except option values and enums, which it only lets code read: those are written through two internal
    /// properties, found by reflection (see <see cref="SetStored"/>).
    /// </summary>
    internal static class NoiseGraphAuthoring
    {
        const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>A new, empty graph asset at path (under Assets/, ending in .noisegraph), replacing any file there.</summary>
        public static NoiseGraph Create(string path)
        {
            if (AssetDatabase.LoadMainAssetAtPath(path) != null) AssetDatabase.DeleteAsset(path);
            return GraphDatabase.CreateGraph<NoiseGraph>(path);
        }

        public static T Add<T>(NoiseGraph graph, Vector2 position = default) where T : NoiseGraphNode, new()
        {
            var node = new T();
            graph.AddNode(node);
            node.Position = position;
            return node;
        }

        /// <summary>
        /// Sets a node option (a dropdown or toggle on the node), then redefines the node so settings that depend on
        /// it appear or disappear. False when the option isn't on the node or wouldn't take the value.
        /// </summary>
        public static bool SetOption<T>(NoiseGraphNode node, string optionName, T value)
        {
            INodeOption option = node.GetNodeOptionByName(optionName);
            // An option is a port underneath; Graph Toolkit's NodeOption exposes it as PortModel.
            if (option?.GetType().GetProperty("PortModel", AnyInstance)?.GetValue(option) is not IPort port) return false;
            if (!port.TrySetValue(value) && !SetStored(port, value)) return false;
            bool set = option.TryGetValue(out T now) && Equals(now, value);
            node.DefineNode();
            return set;
        }

        /// <summary>Sets a setting port's inline value. False when the port isn't on the node or wouldn't take the value.</summary>
        public static bool Set<T>(NoiseGraphNode node, string portName, T value)
        {
            IPort port = node.GetInputPortByName(portName);
            if (port == null) return false;
            if (!port.TrySetValue(value) && !SetStored(port, value)) return false;
            return port.TryGetValue(out T now) && Equals(now, value);
        }

        /// <summary>Wires one node's output into another node's input.</summary>
        public static bool Wire(NoiseGraph graph, NoiseGraphNode from, NoiseGraphNode to, string toPort, string fromPort = NoiseGraphNode.OutPort)
        {
            IPort output = from.GetOutputPortByName(fromPort), input = to.GetInputPortByName(toPort);
            return output != null && input != null && graph.Connect(output, input);
        }

        /// <summary>
        /// Writes a port's stored value directly. The public TrySetValue refuses enums, which Graph Toolkit stores as
        /// its own enum reference type; the port's internal constant converts one when given the enum as an object.
        /// </summary>
        static bool SetStored(object portModel, object value)
        {
            try
            {
                object constant = portModel.GetType().GetProperty("EmbeddedValue", AnyInstance)?.GetValue(portModel);
                PropertyInfo stored = constant?.GetType().GetProperty("ObjectValue", AnyInstance);
                if (stored == null) return false;
                stored.SetValue(constant, value);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
