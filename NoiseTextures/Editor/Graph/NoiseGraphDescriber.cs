using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>The node types a noise graph can hold, by the name they have in the graph window's Add Node menu.</summary>
    internal static class NoiseGraphNodeTypes
    {
        static List<Type> all;

        /// <summary>Every node type that can be added, in menu order (category, then name).</summary>
        public static IReadOnlyList<Type> All
        {
            get
            {
                if (all != null) return all;
                all = new List<Type>();
                foreach (Type type in TypeCache.GetTypesDerivedFrom<NoiseGraphNode>())
                    if (!type.IsAbstract && type.GetCustomAttribute<NodeAttribute>() != null) all.Add(type);
                all.Sort((a, b) => string.CompareOrdinal(CategoryOf(a) + "/" + TitleOf(a), CategoryOf(b) + "/" + TitleOf(b)));
                return all;
            }
        }

        public static string TitleOf(Type type)
        {
            string title = type.GetCustomAttribute<NodeAttribute>()?.Title;
            if (!string.IsNullOrEmpty(title)) return title;
            string name = type.Name;
            return ObjectNames.NicifyVariableName(name.EndsWith("Node") ? name.Substring(0, name.Length - 4) : name);
        }

        public static string CategoryOf(Type type) => type.GetCustomAttribute<NodeAttribute>()?.CategoryPath ?? "";

        /// <summary>A node type by its menu name or class name, ignoring case and spaces ("Radial Falloff", "radialfalloff", "RadialFalloffNode").</summary>
        public static Type Find(string name)
        {
            string key = Key(name);
            foreach (Type type in All)
                if (Key(TitleOf(type)) == key || Key(type.Name) == key || Key(type.Name) == key + "node") return type;
            return null;
        }

        internal static string Key(string name) => (name ?? "").Replace(" ", "").Replace("_", "").ToLowerInvariant();
    }

    /// <summary>
    /// Describes noise graphs as plain data (dictionaries, lists, numbers and text, ready to be written as JSON) and
    /// applies edits given the same way, for tools and agents that work with a graph without the graph window.
    /// Nodes are referred to by their index in the graph, which is the order they were added; removing a node moves
    /// the ones after it down.
    /// </summary>
    internal static class NoiseGraphDescriber
    {
        // ---- Describing ----

        /// <summary>A whole graph: its nodes with their settings and wires, what it bakes, and anything wrong with it.</summary>
        public static Dictionary<string, object> Graph(NoiseGraph graph, string path)
        {
            var nodes = new List<INode>(graph.GetNodes());
            var described = new List<object>();
            for (int i = 0; i < nodes.Count; i++) described.Add(Node(nodes, i));

            var outputs = new List<object>();
            foreach (OutputNode output in graph.Outputs())
            {
                outputs.Add(new Dictionary<string, object>
                {
                    ["node"] = nodes.IndexOf(output),
                    ["texture"] = output.Describe(),
                    ["bakesTo"] = path != null ? NoiseGraphBaker.OutputPath(path, output) : null,
                    ["cells"] = output.Depth,
                });
            }
            var errors = new List<string>();
            var warnings = new List<string>();
            graph.Errors(errors);
            graph.Warnings(warnings);
            return new Dictionary<string, object>
            {
                ["path"] = path,
                ["nodes"] = described,
                ["outputs"] = outputs,
                ["errors"] = errors,
                ["warnings"] = warnings,
            };
        }

        /// <summary>One node: its type, its options and settings with their values, and what each input is wired to.</summary>
        public static Dictionary<string, object> Node(List<INode> nodes, int index)
        {
            INode node = nodes[index];
            var options = new List<object>();
            foreach (INodeOption option in node.NodeOptions)
            {
                var entry = new Dictionary<string, object> { ["name"] = option.Name, ["type"] = TypeName(option.DataType), ["value"] = Plain(GraphValues.Of(option)) };
                AddChoices(entry, option.DataType);
                if (!string.IsNullOrEmpty(option.Tooltip)) entry["about"] = option.Tooltip;
                options.Add(entry);
            }

            var inputs = new List<object>();
            foreach (IPort port in node.GetInputPorts())
            {
                var entry = new Dictionary<string, object> { ["name"] = Label(port), ["type"] = TypeName(port.DataType) };
                if (port.IsConnected)
                {
                    IPort source = port.FirstConnectedPort;
                    entry["from"] = new Dictionary<string, object> { ["node"] = nodes.IndexOf(source.GetNode()), ["port"] = Label(source) };
                }
                else if (!IsWireOnly(port.DataType))
                {
                    entry["value"] = Plain(GraphValues.Of(port));
                }
                AddChoices(entry, port.DataType);
                if (!string.IsNullOrEmpty(port.Tooltip)) entry["about"] = port.Tooltip;
                inputs.Add(entry);
            }

            var outputs = new List<object>();
            foreach (IPort port in node.GetOutputPorts())
                outputs.Add(new Dictionary<string, object> { ["name"] = Label(port), ["type"] = TypeName(port.DataType) });

            var described = new Dictionary<string, object> { ["node"] = index, ["type"] = NodeTitle(node) };
            if (node is Node concrete) described["position"] = new[] { concrete.Position.x, concrete.Position.y };
            described["options"] = options;
            described["inputs"] = inputs;
            described["outputs"] = outputs;
            return described;
        }

        /// <summary>Every node type with the options and inputs a new one starts with. Some inputs only appear for certain option values.</summary>
        public static List<object> NodeTypes()
        {
            // A node only has its ports once it's in a graph, so one of each is added to a scratch graph that's then deleted.
            const string scratch = "Assets/__NoiseGraphNodeTypes." + NoiseGraph.AssetExtension;
            var types = new List<object>();
            try
            {
                NoiseGraph graph = NoiseGraphAuthoring.Create(scratch);
                foreach (Type type in NoiseGraphNodeTypes.All)
                {
                    var node = (NoiseGraphNode)Activator.CreateInstance(type);
                    graph.AddNode(node);
                }
                var nodes = new List<INode>(graph.GetNodes());
                for (int i = 0; i < nodes.Count; i++)
                {
                    Dictionary<string, object> described = Node(nodes, i);
                    described.Remove("node");
                    described.Remove("position");
                    described["category"] = NoiseGraphNodeTypes.CategoryOf(nodes[i].GetType());
                    types.Add(described);
                }
            }
            finally
            {
                AssetDatabase.DeleteAsset(scratch);
            }
            return types;
        }

        static string NodeTitle(INode node)
        {
            switch (node)
            {
                case NoiseGraphNode noise: return NoiseGraphNodeTypes.TitleOf(noise.GetType());
                case IVariableNode variable: return $"Variable ({variable.Variable.VariableKind}): {variable.Variable.Name}";
                case ISubgraphNode subgraph: return "Subgraph: " + (GraphDatabase.GetGraphAssetPath(subgraph.GetSubgraph()) ?? node.Title);
                case IConstantNode: return "Constant";
                default: return node.Title ?? node.GetType().Name;
            }
        }

        static string Label(IPort port) => string.IsNullOrEmpty(port.DisplayName) ? port.Name : port.DisplayName;

        static bool IsWireOnly(Type type) => type == typeof(NoiseField) || type == typeof(NoiseCoordinates);

        static string TypeName(Type type)
        {
            if (type == null) return "unknown";
            if (type == typeof(NoiseField)) return "image";
            if (type == typeof(NoiseCoordinates)) return "coordinates";
            if (type == typeof(float)) return "number";
            if (type == typeof(int)) return "whole number";
            if (type == typeof(bool)) return "true/false";
            if (type == typeof(string)) return "text";
            if (type == typeof(Vector2)) return "[x, y]";
            if (type == typeof(Vector3)) return "[x, y, z]";
            if (type == typeof(AnimationCurve)) return "curve: [[time, value], ...]";
            return type.IsEnum ? "choice" : type.Name;
        }

        static void AddChoices(Dictionary<string, object> entry, Type type)
        {
            if (type == null || !type.IsEnum) return;
            var choices = new List<string>();
            foreach (object value in Enum.GetValues(type)) choices.Add(ChoiceName(value));
            entry["choices"] = choices;
        }

        /// <summary>An enum value as it's written in a description: its name, without the underscore that lets a name start with a digit (_256).</summary>
        static string ChoiceName(object value) => value.ToString().TrimStart('_');

        /// <summary>A value as plain data.</summary>
        public static object Plain(object value)
        {
            switch (value)
            {
                case null: return null;
                case Enum e: return ChoiceName(e);
                case Vector2 v: return new[] { v.x, v.y };
                case Vector3 v: return new[] { v.x, v.y, v.z };
                case AnimationCurve curve:
                    var keys = new List<object>();
                    foreach (Keyframe key in curve.keys) keys.Add(new[] { key.time, key.value, key.inTangent, key.outTangent });
                    return keys;
                case float or int or bool or string: return value;
                default: return value.ToString();
            }
        }

        // ---- Editing ----

        /// <summary>
        /// Sets an option or a setting by name, from plain data. Options and settings share one namespace here, as they
        /// do on the node: "Type", "Frequency". False, with the reason, when the name isn't on the node or the value doesn't fit.
        /// </summary>
        public static bool Set(NoiseGraphNode node, string name, object plain, out string error)
        {
            error = null;
            INodeOption option = FindOption(node, name);
            if (option != null) return Apply(nameof(NoiseGraphAuthoring.SetOption), node, option.Name, option.DataType, plain, out error);

            IPort port = FindInput(node, name);
            if (port == null)
            {
                error = $"{NoiseGraphNodeTypes.TitleOf(node.GetType())} has no option or setting called \"{name}\". It has: {string.Join(", ", Names(node))}.";
                return false;
            }
            if (IsWireOnly(port.DataType))
            {
                error = $"\"{port.Name}\" takes a wire, not a value. Use connect.";
                return false;
            }
            if (port.IsConnected)
            {
                error = $"\"{port.Name}\" is wired to another node, which is where its value comes from. Disconnect it first.";
                return false;
            }
            return Apply(nameof(NoiseGraphAuthoring.Set), node, port.Name, port.DataType, plain, out error);
        }

        /// <summary>True when the name is one of the node's options, which have to be set before the settings that depend on them.</summary>
        public static bool IsOption(NoiseGraphNode node, string name) => FindOption(node, name) != null;

        static bool Apply(string method, NoiseGraphNode node, string name, Type type, object plain, out string error)
        {
            if (!TryConvert(plain, type, out object value, out error))
            {
                error = $"\"{name}\": {error}";
                return false;
            }
            MethodInfo typed = typeof(NoiseGraphAuthoring).GetMethod(method, BindingFlags.Public | BindingFlags.Static).MakeGenericMethod(type);
            if ((bool)typed.Invoke(null, new[] { node, name, value })) return true;
            error = $"\"{name}\" wouldn't take the value {Plain(value)}.";
            return false;
        }

        static INodeOption FindOption(INode node, string name)
        {
            string key = NoiseGraphNodeTypes.Key(name);
            foreach (INodeOption option in node.NodeOptions)
                if (NoiseGraphNodeTypes.Key(option.Name) == key) return option;
            return null;
        }

        /// <summary>An input port by its name, ignoring case and spaces.</summary>
        public static IPort FindInput(INode node, string name) => FindPort(node.GetInputPorts(), name);

        /// <summary>An output port by its name, ignoring case and spaces; with no name, the node's first output.</summary>
        public static IPort FindOutput(INode node, string name)
        {
            if (!string.IsNullOrEmpty(name)) return FindPort(node.GetOutputPorts(), name);
            foreach (IPort port in node.GetOutputPorts()) return port;
            return null;
        }

        static IPort FindPort(IEnumerable<IPort> ports, string name)
        {
            string key = NoiseGraphNodeTypes.Key(name);
            foreach (IPort port in ports)
                if (NoiseGraphNodeTypes.Key(port.Name) == key || NoiseGraphNodeTypes.Key(port.DisplayName) == key) return port;
            return null;
        }

        static List<string> Names(INode node)
        {
            var names = new List<string>();
            foreach (INodeOption option in node.NodeOptions) names.Add(option.Name);
            foreach (IPort port in node.GetInputPorts())
                if (!IsWireOnly(port.DataType)) names.Add(port.Name);
            return names;
        }

        /// <summary>Plain data (a number, text, true/false, or a list of them) as a value of the given type.</summary>
        public static bool TryConvert(object plain, Type type, out object value, out string error)
        {
            value = null;
            error = null;
            CultureInfo culture = CultureInfo.InvariantCulture;
            try
            {
                if (type.IsEnum)
                {
                    string text = System.Convert.ToString(plain, culture)?.Trim() ?? "";
                    string key = NoiseGraphNodeTypes.Key(text);
                    foreach (object choice in Enum.GetValues(type))
                    {
                        if (NoiseGraphNodeTypes.Key(choice.ToString()) != key) continue;
                        value = choice;
                        return true;
                    }
                    var choices = new List<string>();
                    foreach (object choice in Enum.GetValues(type)) choices.Add(ChoiceName(choice));
                    error = $"\"{text}\" isn't one of {string.Join(", ", choices)}.";
                    return false;
                }
                if (type == typeof(float)) value = System.Convert.ToSingle(plain, culture);
                else if (type == typeof(int)) value = System.Convert.ToInt32(plain, culture);
                else if (type == typeof(bool)) value = plain is string word ? bool.Parse(word) : System.Convert.ToBoolean(plain, culture);
                else if (type == typeof(string)) value = System.Convert.ToString(plain, culture) ?? "";
                else if (type == typeof(Vector2) || type == typeof(Vector3))
                {
                    int count = type == typeof(Vector2) ? 2 : 3;
                    float[] numbers = Numbers(plain, count, count);
                    value = count == 2 ? new Vector2(numbers[0], numbers[1]) : (object)new Vector3(numbers[0], numbers[1], numbers[2]);
                }
                else if (type == typeof(AnimationCurve)) value = Curve(plain);
                else
                {
                    error = $"values of type {type.Name} can't be set from data.";
                    return false;
                }
                return true;
            }
            catch (Exception exception) when (exception is FormatException || exception is InvalidCastException || exception is OverflowException || exception is ArgumentException)
            {
                error = $"{Plain(plain) ?? "nothing"} isn't a {TypeName(type)}.";
                return false;
            }
        }

        static float[] Numbers(object plain, int min, int max)
        {
            if (plain is string || plain is not IEnumerable list) throw new FormatException();
            var numbers = new List<float>();
            foreach (object item in list) numbers.Add(System.Convert.ToSingle(item, CultureInfo.InvariantCulture));
            if (numbers.Count < min || numbers.Count > max) throw new FormatException();
            return numbers.ToArray();
        }

        /// <summary>A curve from a list of keys: [time, value] for a smooth curve through the points, or [time, value, inTangent, outTangent].</summary>
        static AnimationCurve Curve(object plain)
        {
            if (plain is string || plain is not IEnumerable list) throw new FormatException();
            var keys = new List<Keyframe>();
            var smooth = new List<int>();
            foreach (object item in list)
            {
                float[] numbers = Numbers(item, 2, 4);
                if (numbers.Length == 3) throw new FormatException();
                if (numbers.Length == 2) smooth.Add(keys.Count);
                keys.Add(numbers.Length == 4 ? new Keyframe(numbers[0], numbers[1], numbers[2], numbers[3]) : new Keyframe(numbers[0], numbers[1]));
            }
            var curve = new AnimationCurve(keys.ToArray());
            foreach (int index in smooth) curve.SmoothTangents(index, 0f);
            return curve;
        }

        // ---- Rendering to a file ----

        /// <summary>What <see cref="Render"/> found: where the image went and what's in it.</summary>
        public sealed class RenderResult
        {
            public string Path;
            public string Shows;
            public int Width, Height, Cell, Cells;
            /// <summary>Per channel (one for a grayscale image, else red, green, blue, alpha): the darkest, brightest and average value.</summary>
            public float[] Min, Max, Average;
            public List<string> Problems = new List<string>();
        }

        /// <summary>
        /// Writes one cell of a node's image to an 8-bit PNG, as stored (what a bake would hold), and measures it.
        /// With no node, the graph's first Output. An Output or Preview node shows what it's given; any other node
        /// shows one of its image outputs, at the first Output's size. Throws InvalidOperationException with the
        /// reason when there's nothing to show.
        /// </summary>
        public static RenderResult Render(NoiseGraph graph, INode node, string portName, int cell, string outputPath)
        {
            OutputNode first = graph.FindOutput();
            node ??= first;
            if (node == null) throw new InvalidOperationException("The graph has no Output node; say which node to render.");

            var result = new RenderResult();
            NativeArray<float4> pixels;
            bool colour;
            OutputNode output = node as OutputNode ?? first;
            int cells = output != null ? output.Depth : 1;
            cell = Mathf.Clamp(cell, 0, cells - 1);
            if (node is OutputNode || node is PreviewNode)
            {
                var target = (NoiseGraphNode)node;
                colour = target is OutputNode shown ? !shown.Grayscale : !((PreviewNode)target).Grayscale;
                pixels = NoiseGraphEvaluator.RenderCell(target, output, cell, Allocator.TempJob, result.Problems, out _);
                result.Shows = NoiseGraphNodeTypes.TitleOf(node.GetType());
            }
            else
            {
                if (node is not NoiseGraphNode source || node is ScalarNode)
                    throw new InvalidOperationException($"{NodeTitle(node)} doesn't produce an image.");
                IPort port = FindOutput(node, portName);
                if (port == null || port.DataType != typeof(NoiseField))
                    throw new InvalidOperationException(string.IsNullOrEmpty(portName)
                        ? $"{NodeTitle(node)} produces {TypeName(port?.DataType)}, not an image."
                        : $"{NodeTitle(node)} has no image output called \"{portName}\".");
                colour = false;
                using var evaluator = new NoiseGraphEvaluator(NoiseGraphContext.For(output, cell));
                if (!evaluator.TryNodeImage(source, port.Name, out NativeArray<float> image))
                    throw new InvalidOperationException($"{NodeTitle(node)} didn't produce an image.");
                pixels = new NativeArray<float4>(evaluator.Compose(image, image, image, evaluator.Constant(1f)), Allocator.TempJob);
                result.Problems.AddRange(evaluator.Problems);
                result.Shows = $"{NodeTitle(node)}.{port.Name}";
            }

            try
            {
                int size = (int)Math.Round(Math.Sqrt(pixels.Length));
                int channels = colour ? 4 : 1;
                var min = new float[channels];
                var max = new float[channels];
                var total = new double[channels];
                for (int c = 0; c < channels; c++)
                {
                    min[c] = float.MaxValue;
                    max[c] = float.MinValue;
                }
                for (int i = 0; i < pixels.Length; i++)
                {
                    float4 pixel = pixels[i];
                    for (int c = 0; c < channels; c++)
                    {
                        min[c] = Mathf.Min(min[c], pixel[c]);
                        max[c] = Mathf.Max(max[c], pixel[c]);
                        total[c] += pixel[c];
                    }
                }
                result.Min = min;
                result.Max = max;
                result.Average = new float[channels];
                for (int c = 0; c < channels; c++) result.Average[c] = (float)(total[c] / pixels.Length);
                result.Width = result.Height = size;
                result.Cell = cell;
                result.Cells = cells;

                string full = System.IO.Path.GetFullPath(outputPath);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full));
                File.WriteAllBytes(full, NoiseTextureGenerator.EncodePng(pixels, (uint)size, (uint)size, colour ? 4 : 3, false));
                result.Path = outputPath.Replace('\\', '/');
                return result;
            }
            finally
            {
                pixels.Dispose();
            }
        }
    }
}
