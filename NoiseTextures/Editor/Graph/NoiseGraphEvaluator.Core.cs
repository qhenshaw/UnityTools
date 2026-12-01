using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Evaluates one cell of a noise graph straight from the Graph Toolkit model, one whole-image buffer per node
    /// output. Nodes are evaluated on demand, walking back from the node asked for, and only once each. Subgraph
    /// nodes are followed into their graph, each use of a subgraph being its own scope. With a
    /// <see cref="NoiseGraphCache"/>, a node whose settings and inputs haven't changed since an earlier evaluation
    /// isn't worked out again. Dispose it to free every buffer it still owns, including the ones it returned.
    /// </summary>
    internal sealed partial class NoiseGraphEvaluator : IDisposable
    {
        /// <summary>Subgraphs nested deeper than this are an error, which also stops a subgraph that contains itself.</summary>
        public const int MaxSubgraphDepth = 16;

        public readonly NoiseGraphContext Context;
        public int Size => Context.Size;
        public readonly List<string> Problems = new List<string>();
        /// <summary>How many nodes were worked out this time.</summary>
        public int NodeCount { get; private set; }
        /// <summary>How many nodes' results came from the cache instead.</summary>
        public int CachedCount { get; private set; }

        /// <summary>
        /// The evaluator working out a node right now, so a node reading one of its own settings gets what's wired
        /// into it (a curve's value this frame, a subgraph's input) without being handed the evaluator.
        /// </summary>
        internal static NoiseGraphEvaluator Current { get; private set; }

        /// <summary>The main graph, or one use of a subgraph: two nodes using the same subgraph get separate results.</summary>
        sealed class Scope
        {
            public Scope Outer;
            public ISubgraphNode Node;
            public Graph Graph;
            public int Depth;
            public readonly Dictionary<INode, Scope> Children = new Dictionary<INode, Scope>();
        }

        /// <summary>An output port in a scope, or (Node null) a subgraph node's unwired input, whose inline value is what's read.</summary>
        struct Link
        {
            public Scope Scope;
            public INode Node;
            public IPort Port;
        }

        readonly NoiseGraphCache cache;
        readonly Scope root = new Scope();
        Scope scope;
        int scalarDepth;

        readonly Dictionary<(Scope, INode, string), NativeArray<float>> fields = new Dictionary<(Scope, INode, string), NativeArray<float>>();
        readonly Dictionary<(Scope, INode, string), NativeArray<float3>> coordinates = new Dictionary<(Scope, INode, string), NativeArray<float3>>();
        readonly Dictionary<float, NativeArray<float>> constants = new Dictionary<float, NativeArray<float>>();
        readonly HashSet<(Scope, INode)> done = new HashSet<(Scope, INode)>();
        readonly HashSet<(Scope, INode)> running = new HashSet<(Scope, INode)>();
        readonly Dictionary<(Scope, INode), Hash128> keys = new Dictionary<(Scope, INode), Hash128>();
        readonly HashSet<(Scope, INode)> keying = new HashSet<(Scope, INode)>();
        // Buffers a node made are kept apart from everything else, because the cache takes over the ones that are node outputs.
        readonly List<NativeArray<float>> ownedFields = new List<NativeArray<float>>();
        readonly List<NativeArray<float3>> ownedCoordinates = new List<NativeArray<float3>>();
        readonly List<IDisposable> ownedOther = new List<IDisposable>();
        NativeArray<float3> plain;

        int Count => Size * Size;
        // Buffers the cache may keep have to outlive this evaluator.
        Allocator BufferAllocator => cache != null ? Allocator.Persistent : Allocator.TempJob;

        public NoiseGraphEvaluator(NoiseGraphContext context, NoiseGraphCache cache = null)
        {
            context.Size = Mathf.Max(1, context.Size);
            context.Depth = Mathf.Max(1, context.Depth);
            Context = context;
            this.cache = cache;
            scope = root;
        }

        public void Dispose()
        {
            foreach (NativeArray<float> buffer in ownedFields) buffer.Dispose();
            foreach (NativeArray<float3> buffer in ownedCoordinates) buffer.Dispose();
            foreach (IDisposable buffer in ownedOther) buffer.Dispose();
            ownedFields.Clear();
            ownedCoordinates.Clear();
            ownedOther.Clear();
        }

        /// <summary>
        /// One finished cell of the texture (a frame, variation or slice) as the given node shows it: an Output node
        /// with its flipbook Brightness and Loop Crossfade applied, or a Preview node's input as it is.
        /// <paramref name="output"/> is the Output whose size and layout the cell is evaluated for. The caller disposes the result.
        /// </summary>
        /// <param name="port">One of the target's inputs to show instead of its image, as grayscale (the Output's Normal In, say).</param>
        public static NativeArray<float4> RenderCell(NoiseGraphNode target, OutputNode output, int slice, Allocator allocator,
            List<string> problems, out int nodeCount, NoiseGraphCache cache = null, string port = null)
        {
            NoiseGraphContext context = NoiseGraphContext.For(output, slice);
            var result = new NativeArray<float4>(context.Size * context.Size, allocator, NativeArrayOptions.UninitializedMemory);
            try
            {
                using var evaluator = new NoiseGraphEvaluator(context, cache);
                evaluator.Pixels(target, port).CopyTo(result);
                nodeCount = evaluator.NodeCount;
                if (target == output && output != null && context.IsFlipbook)
                {
                    // Over the last part of the loop, fade toward how the frame continues from the cycle before
                    // (time - 1), which is exactly where frame 0 picks up. Curves keep this frame's values.
                    float crossfade = Mathf.Clamp(output.Setting("Loop Crossfade", 0f, evaluator), 0f, 0.5f);
                    if (crossfade > 0f && context.Time > 1f - crossfade)
                    {
                        NoiseGraphContext before = context;
                        before.Time = context.Time - 1f;
                        using var previous = new NoiseGraphEvaluator(before, cache);
                        float weight = math.smoothstep(1f - crossfade, 1f, context.Time);
                        new LerpJob { pixels = result, other = previous.Pixels(target, port), weight = weight }.Schedule(result.Length, 4096).Complete();
                        nodeCount += previous.NodeCount;
                    }
                    float brightness = Mathf.Max(0f, output.Setting("Brightness", 1f, evaluator));
                    if (brightness != 1f) new ScaleJob { pixels = result, scale = brightness }.Schedule(result.Length, 4096).Complete();
                }
                problems?.AddRange(evaluator.Problems);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The image of an Output or Preview node: grayscale repeated in R, G and B with alpha 1, or its four channels.
        /// </summary>
        public NativeArray<float4> Pixels(NoiseGraphNode target, string port = null)
        {
            if (root.Graph == null) root.Graph = target.Graph;
            if (port != null)
            {
                NativeArray<float> input = FieldInput(target, port, 0f);
                return Compose(input, input, input, Constant(1f));
            }
            bool rgba = target is OutputNode output ? !output.Grayscale : target is PreviewNode preview && !preview.Grayscale;
            if (rgba)
                return Compose(FieldInput(target, "R", 0f), FieldInput(target, "G", 0f), FieldInput(target, "B", 0f), FieldInput(target, "A", 1f));
            NativeArray<float> value = FieldInput(target, NoiseGraphNode.InPort, 0f);
            return Compose(value, value, value, Constant(1f));
        }

        /// <summary>The image a node sends out of one of its outputs, for looking at a node that isn't an Output or Preview.</summary>
        public bool TryNodeImage(NoiseGraphNode node, string portName, out NativeArray<float> image)
        {
            if (root.Graph == null) root.Graph = node.Graph;
            Ensure(root, node);
            return fields.TryGetValue((root, node, portName), out image);
        }

        // ---- What nodes ask for ----

        /// <summary>The image wired into a node's input, or one flat value when nothing is.</summary>
        public NativeArray<float> FieldInput(NoiseGraphNode node, string portName, float fallback)
        {
            if (TrySource(node, portName, out Link link) && fields.TryGetValue((link.Scope, link.Node, link.Port.Name), out NativeArray<float> field)) return field;
            return Constant(fallback);
        }

        /// <summary>The coordinates wired into a node's input, or straight across the texture when nothing is.</summary>
        public NativeArray<float3> CoordinatesInput(NoiseGraphNode node, string portName)
        {
            if (TrySource(node, portName, out Link link) && coordinates.TryGetValue((link.Scope, link.Node, link.Port.Name), out NativeArray<float3> coords)) return coords;
            if (!plain.IsCreated)
            {
                plain = new NativeArray<float3>(Count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                ownedOther.Add(plain);
                new PlainCoordinatesJob { size = Size, z = Context.Z, output = plain }.Schedule(Count, 4096).Complete();
            }
            return plain;
        }

        public void SetField(NoiseGraphNode node, string portName, NativeArray<float> field) => fields[(scope, node, portName)] = field;
        public void SetCoordinates(NoiseGraphNode node, string portName, NativeArray<float3> coords) => coordinates[(scope, node, portName)] = coords;

        /// <summary>
        /// What's wired into a setting port: a constant, a variable's default, the value a subgraph was given for one
        /// of its inputs, or a <see cref="ScalarNode"/>'s number at the frame being evaluated.
        /// </summary>
        internal T Value<T>(IPort port, T fallback)
        {
            if (!TryFollow(scope, port, out Link link)) return fallback;
            switch (link.Node)
            {
                case null: return link.Port.TryGetValue(out T inline) ? inline : fallback;
                case IConstantNode constant: return constant.TryGetValue(out T value) ? value : fallback;
                case IVariableNode variable: return variable.Variable.TryGetDefaultValue(out T initial) ? initial : fallback;
                case ScalarNode scalar:
                    object number = ScalarValue(link.Scope, scalar);
                    return number is T typed ? typed : fallback;
                default: return fallback;
            }
        }

        /// <summary>An image of one flat value.</summary>
        public NativeArray<float> Constant(float value)
        {
            if (constants.TryGetValue(value, out NativeArray<float> buffer)) return buffer;
            buffer = new NativeArray<float>(Count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            ownedOther.Add(buffer);
            new FillJob { value = value, output = buffer }.Schedule(Count, 4096).Complete();
            constants[value] = buffer;
            return buffer;
        }

        /// <summary>A new image-sized buffer, freed with the evaluator unless it becomes a node's output and the cache keeps it.</summary>
        NativeArray<T> NewBuffer<T>() where T : struct
        {
            var buffer = new NativeArray<T>(Count, BufferAllocator, NativeArrayOptions.UninitializedMemory);
            switch (buffer)
            {
                case NativeArray<float> field: ownedFields.Add(field); break;
                case NativeArray<float3> coords: ownedCoordinates.Add(coords); break;
                default: ownedOther.Add((IDisposable)buffer); break;
            }
            return buffer;
        }

        /// <summary>Hands a buffer made elsewhere to the evaluator to free.</summary>
        void Own<T>(NativeArray<T> buffer) where T : struct => ownedOther.Add(buffer);

        // ---- Walking the graph ----

        /// <summary>The noise node output wired into an input, with its node worked out. False when unwired or unusable.</summary>
        bool TrySource(NoiseGraphNode node, string portName, out Link link)
        {
            link = default;
            IPort port = node.GetInputPortByName(portName);
            if (!TryFollow(scope, port, out link)) return false;
            if (link.Node is NoiseGraphNode source && !(source is ScalarNode))
            {
                Ensure(link.Scope, source);
                return true;
            }
            if (link.Node != null)
                Problems.Add($"{node.GetType().Name}: what's wired into {portName} isn't an image or coordinates, so it's ignored.");
            return false;
        }

        /// <summary>
        /// Follows the wire into an input back to what produces it, through subgraph boundaries: into a subgraph node
        /// by its Output variable, and out of a subgraph by its Input variable to whatever the subgraph node was given.
        /// </summary>
        bool TryFollow(Scope from, IPort input, out Link link)
        {
            link = default;
            if (input == null || !input.IsConnected) return false;
            Scope at = from;
            IPort source = input.FirstConnectedPort;
            for (int hops = 0; hops < MaxSubgraphDepth * 4 && source != null; hops++)
            {
                INode node = source.GetNode();
                switch (node)
                {
                    case ISubgraphNode subgraph:
                    {
                        Scope child = Child(at, subgraph);
                        IPort inner = child != null ? OutputVariableInput(child.Graph, Label(source)) : null;
                        if (inner == null || !inner.IsConnected) return false;
                        at = child;
                        source = inner.FirstConnectedPort;
                        continue;
                    }
                    case IVariableNode variable when variable.Variable.VariableKind == VariableKind.Input && at.Node != null:
                    {
                        IPort outer = PortLabelled(at.Node.GetInputPorts(), variable.Variable.Name);
                        if (outer == null) return false;
                        at = at.Outer;
                        if (!outer.IsConnected)
                        {
                            link = new Link { Scope = at, Node = null, Port = outer };
                            return true;
                        }
                        source = outer.FirstConnectedPort;
                        continue;
                    }
                    default:
                        link = new Link { Scope = at, Node = node, Port = source };
                        return node != null;
                }
            }
            return false;
        }

        /// <summary>The scope for one subgraph node, or null (with a problem noted) when it has no usable graph.</summary>
        Scope Child(Scope outer, ISubgraphNode node)
        {
            if (outer.Children.TryGetValue(node, out Scope child)) return child;
            Graph graph = node.GetSubgraph();
            if (graph == null) Problems.Add("A subgraph node has no graph, so it's ignored.");
            else if (outer.Depth + 1 > MaxSubgraphDepth || Contains(outer, graph))
            {
                Problems.Add($"A subgraph contains itself, or subgraphs are nested more than {MaxSubgraphDepth} deep.");
                graph = null;
            }
            child = graph != null ? new Scope { Outer = outer, Node = node, Graph = graph, Depth = outer.Depth + 1 } : null;
            outer.Children[node] = child;
            return child;
        }

        static bool Contains(Scope scope, Graph graph)
        {
            for (Scope s = scope; s != null; s = s.Outer)
                if (s.Graph == graph) return true;
            return false;
        }

        /// <summary>A subgraph node's ports are labelled with the variable they stand for.</summary>
        static string Label(IPort port) => string.IsNullOrEmpty(port.DisplayName) ? port.Name : port.DisplayName;

        static IPort PortLabelled(IEnumerable<IPort> ports, string label)
        {
            foreach (IPort port in ports)
                if (Label(port) == label) return port;
            return null;
        }

        /// <summary>The input of a subgraph's Output variable node: what the subgraph sends out under that name.</summary>
        static IPort OutputVariableInput(Graph graph, string name)
        {
            foreach (INode node in graph.GetNodes())
            {
                if (node is not IVariableNode variable || variable.Variable.VariableKind != VariableKind.Output || variable.Variable.Name != name) continue;
                foreach (IPort port in node.GetInputPorts()) return port;
            }
            return null;
        }

        /// <summary>Works a node out in its scope, once: from the cache when its key is there, else by running it.</summary>
        void Ensure(Scope at, NoiseGraphNode node)
        {
            var id = (at, (INode)node);
            if (done.Contains(id)) return;
            if (!running.Add(id))
            {
                Problems.Add("The graph has a cycle: a node's output leads back into its own input.");
                return;
            }
            Scope previousScope = scope;
            NoiseGraphEvaluator previousCurrent = Current;
            scope = at;
            Current = this;
            try
            {
                Hash128 key = cache != null ? Key(at, node) : default;
                if (cache != null && cache.TryGet(key, out NoiseGraphCache.Entry cached))
                {
                    foreach (KeyValuePair<string, NativeArray<float>> field in cached.Fields) fields[(at, node, field.Key)] = field.Value;
                    foreach (KeyValuePair<string, NativeArray<float3>> coords in cached.Coordinates) coordinates[(at, node, coords.Key)] = coords.Value;
                    Problems.AddRange(cached.Problems);
                    CachedCount++;
                }
                else
                {
                    int problemsBefore = Problems.Count;
                    node.Evaluate(this);
                    NodeCount++;
                    if (cache != null) Store(key, at, node, problemsBefore);
                }
            }
            finally
            {
                scope = previousScope;
                Current = previousCurrent;
                running.Remove(id);
                done.Add(id);
            }
        }

        float ScalarValue(Scope at, ScalarNode node)
        {
            // Number nodes wired in a ring would never finish.
            if (scalarDepth > 64) return 0f;
            Scope previousScope = scope;
            NoiseGraphEvaluator previousCurrent = Current;
            scope = at;
            Current = this;
            scalarDepth++;
            try
            {
                return node.Value(this);
            }
            finally
            {
                scalarDepth--;
                scope = previousScope;
                Current = previousCurrent;
            }
        }

        // ---- The cache ----

        /// <summary>
        /// A number that's the same whenever a node would produce the same result: its type, the cell being
        /// evaluated, its options and settings, and the keys of everything wired into it.
        /// </summary>
        Hash128 Key(Scope at, NoiseGraphNode node)
        {
            var id = (at, (INode)node);
            if (keys.TryGetValue(id, out Hash128 known)) return known;
            var hash = new Hash128();
            hash.Append(node.GetType().FullName);
            hash.Append(Context.Size);
            hash.Append(Context.Depth);
            hash.Append(Context.Slice);
            hash.Append(Context.Is3D ? 1 : 0);
            hash.Append(Context.IsFlipbook ? 1 : 0);
            hash.Append(Context.Time);
            hash.Append(Context.CurveTime);
            hash.Append(Context.SeedOffset);
            if (!keying.Add(id))
            {
                hash.Append("cycle");
                return hash;
            }
            try
            {
                foreach (INodeOption option in node.NodeOptions)
                {
                    hash.Append(option.Name);
                    GraphValues.Append(ref hash, GraphValues.Of(option));
                }
                foreach (IPort port in node.GetInputPorts())
                {
                    hash.Append(port.Name);
                    if (!port.IsConnected)
                    {
                        GraphValues.Append(ref hash, GraphValues.Of(port));
                        continue;
                    }
                    if (!TryFollow(at, port, out Link link))
                    {
                        hash.Append("unresolved");
                        continue;
                    }
                    switch (link.Node)
                    {
                        case null: GraphValues.Append(ref hash, GraphValues.Of(link.Port)); break;
                        case ScalarNode scalar: hash.Append(ScalarValue(link.Scope, scalar)); break;
                        case NoiseGraphNode source:
                            Hash128 sourceKey = Key(link.Scope, source);
                            hash.Append(ref sourceKey);
                            hash.Append(link.Port.Name);
                            break;
                        case IConstantNode constant: GraphValues.Append(ref hash, GraphValues.Of(constant)); break;
                        case IVariableNode variable: GraphValues.Append(ref hash, GraphValues.Of(variable.Variable)); break;
                        default: hash.Append("other"); break;
                    }
                }
            }
            finally
            {
                keying.Remove(id);
            }
            keys[id] = hash;
            return hash;
        }

        /// <summary>Hands a node's outputs to the cache, which owns them from here on.</summary>
        void Store(Hash128 key, Scope at, NoiseGraphNode node, int problemsBefore)
        {
            var entry = new NoiseGraphCache.Entry();
            foreach (IPort port in node.GetOutputPorts())
            {
                // A node's own buffer changes hands; one it passed along from elsewhere (an unchanged input, a flat
                // value) belongs to someone else, so the cache gets a copy.
                if (fields.TryGetValue((at, node, port.Name), out NativeArray<float> field))
                    entry.Fields[port.Name] = Release(ownedFields, field) ? field : new NativeArray<float>(field, Allocator.Persistent);
                if (coordinates.TryGetValue((at, node, port.Name), out NativeArray<float3> coords))
                    entry.Coordinates[port.Name] = Release(ownedCoordinates, coords) ? coords : new NativeArray<float3>(coords, Allocator.Persistent);
            }
            for (int i = problemsBefore; i < Problems.Count; i++) entry.Problems.Add(Problems[i]);
            cache.Add(key, entry);
        }

        static bool Release<T>(List<NativeArray<T>> owned, NativeArray<T> buffer) where T : struct
        {
            for (int i = 0; i < owned.Count; i++)
            {
                if (!owned[i].Equals(buffer)) continue;
                owned.RemoveAt(i);
                return true;
            }
            return false;
        }

        // ---- Shared helpers ----

        /// <summary>
        /// A remap's Min and Max slid so the image erodes (amount 0 to 1) until even its brightest value falls below
        /// them, or grows (0 to -1) until its darkest value is above them.
        /// </summary>
        public static Vector2 Dissolve(Vector2 remap, float amount)
        {
            if (amount == 0f) return remap;
            float half = Mathf.Abs(remap.y - remap.x) * 0.5f;
            float start = (remap.x + remap.y) * 0.5f;
            float center = amount > 0f ? Mathf.Lerp(start, 1f + half, amount) : Mathf.Lerp(start, -half, -amount);
            float shift = center - start;
            return new Vector2(remap.x + shift, remap.y + shift);
        }

        /// <summary>The darkest and brightest value of an image.</summary>
        public static (float min, float max) Range(NativeArray<float> field)
        {
            var result = new NativeArray<float>(2, Allocator.TempJob);
            try
            {
                new RangeJob { field = field, result = result }.Schedule().Complete();
                return (result[0], result[1]);
            }
            finally
            {
                result.Dispose();
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct RangeJob : IJob
        {
            [ReadOnly] public NativeArray<float> field;
            [WriteOnly] public NativeArray<float> result;

            public void Execute()
            {
                float lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < field.Length; i++)
                {
                    lo = math.min(lo, field[i]);
                    hi = math.max(hi, field[i]);
                }
                result[0] = lo;
                result[1] = hi;
            }
        }
    }
}
