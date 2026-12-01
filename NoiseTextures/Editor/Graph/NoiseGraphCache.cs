using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using Unity.Mathematics;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Node results kept between evaluations of a graph, so an edit only reworks the nodes it affects and a looping
    /// flipbook isn't regenerated every time round. Results are looked up by a key that changes whenever the node's
    /// settings, its inputs or the cell being evaluated do, so a stale result is never found; it just stops being
    /// used and is dropped once the cache is over its budget. Dispose it to free the memory.
    /// </summary>
    internal sealed class NoiseGraphCache : IDisposable
    {
        /// <summary>One node's outputs, by output port name.</summary>
        public sealed class Entry
        {
            public readonly Dictionary<string, NativeArray<float>> Fields = new Dictionary<string, NativeArray<float>>();
            public readonly Dictionary<string, NativeArray<float3>> Coordinates = new Dictionary<string, NativeArray<float3>>();
            /// <summary>What the node had to say about its settings, repeated each time its result is reused.</summary>
            public readonly List<string> Problems = new List<string>();
            internal long Bytes;
            internal int LastUsed;
        }

        /// <summary>How much memory results may take before the least recently used are dropped.</summary>
        public long Budget = 384L * 1024 * 1024;

        readonly Dictionary<Hash128, Entry> entries = new Dictionary<Hash128, Entry>();
        readonly List<KeyValuePair<Hash128, Entry>> oldestFirst = new List<KeyValuePair<Hash128, Entry>>();
        int round;

        public long Bytes { get; private set; }
        public int Count => entries.Count;

        /// <summary>Marks the start of a render. Results used from here on aren't dropped by the next <see cref="Trim"/>.</summary>
        public void Begin() => round++;

        public bool TryGet(Hash128 key, out Entry entry)
        {
            if (!entries.TryGetValue(key, out entry)) return false;
            entry.LastUsed = round;
            return true;
        }

        /// <summary>Takes ownership of an entry's buffers.</summary>
        public void Add(Hash128 key, Entry entry)
        {
            if (entries.TryGetValue(key, out Entry replaced)) Free(replaced);
            foreach (NativeArray<float> field in entry.Fields.Values) entry.Bytes += (long)field.Length * sizeof(float);
            foreach (NativeArray<float3> coords in entry.Coordinates.Values) entry.Bytes += (long)coords.Length * 3 * sizeof(float);
            entry.LastUsed = round;
            entries[key] = entry;
            Bytes += entry.Bytes;
        }

        /// <summary>
        /// Drops the results that have gone longest unused until the cache is back within its budget. Call it after a
        /// render, never during one: an evaluator may still be reading results it found.
        /// </summary>
        public void Trim()
        {
            if (Bytes <= Budget) return;
            oldestFirst.Clear();
            foreach (KeyValuePair<Hash128, Entry> pair in entries)
                if (pair.Value.LastUsed != round) oldestFirst.Add(pair);
            oldestFirst.Sort((a, b) => a.Value.LastUsed.CompareTo(b.Value.LastUsed));
            foreach (KeyValuePair<Hash128, Entry> pair in oldestFirst)
            {
                if (Bytes <= Budget) break;
                entries.Remove(pair.Key);
                Free(pair.Value);
            }
            oldestFirst.Clear();
        }

        public void Clear()
        {
            foreach (Entry entry in entries.Values) Free(entry);
            entries.Clear();
        }

        public void Dispose() => Clear();

        void Free(Entry entry)
        {
            foreach (NativeArray<float> field in entry.Fields.Values)
                if (field.IsCreated) field.Dispose();
            foreach (NativeArray<float3> coords in entry.Coordinates.Values)
                if (coords.IsCreated) coords.Dispose();
            Bytes -= entry.Bytes;
        }
    }

    /// <summary>
    /// Reads Graph Toolkit values whose type is only known at run time. Its ports, options, constants and variables
    /// are read through generic methods, so those are reached by reflection, once per type.
    /// </summary>
    internal static class GraphValues
    {
        static readonly Dictionary<(Type, Type), MethodInfo> Methods = new Dictionary<(Type, Type), MethodInfo>();
        [ThreadStatic] static object[] arguments;

        public static object Of(IPort port) => Read(typeof(IPort), nameof(IPort.TryGetValue), port.DataType, port);
        public static object Of(INodeOption option) => Read(typeof(INodeOption), nameof(INodeOption.TryGetValue), option.DataType, option);
        public static object Of(IConstantNode constant) => Read(typeof(IConstantNode), nameof(IConstantNode.TryGetValue), constant.DataType, constant);
        public static object Of(IVariable variable) => Read(typeof(IVariable), nameof(IVariable.TryGetDefaultValue), variable.DataType, variable);

        static object Read(Type owner, string method, Type dataType, object target)
        {
            if (dataType == null || target == null) return null;
            if (!Methods.TryGetValue((owner, dataType), out MethodInfo typed))
            {
                try
                {
                    typed = owner.GetMethod(method)?.MakeGenericMethod(dataType);
                }
                catch (Exception)
                {
                    typed = null;
                }
                Methods[(owner, dataType)] = typed;
            }
            if (typed == null) return null;
            arguments ??= new object[1];
            arguments[0] = null;
            try
            {
                return (bool)typed.Invoke(target, arguments) ? arguments[0] : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Adds a value to a hash exactly where its type allows, so two different settings never look alike.</summary>
        public static void Append(ref Hash128 hash, object value)
        {
            switch (value)
            {
                case null: hash.Append(0); break;
                case float f: hash.Append(f); break;
                case int i: hash.Append(i); break;
                case bool b: hash.Append(b ? 1 : 2); break;
                case string s: hash.Append(s); break;
                case Enum e: hash.Append(Convert.ToInt32(e)); break;
                case Vector2 v: hash.Append(v.x); hash.Append(v.y); break;
                case Vector3 v: hash.Append(v.x); hash.Append(v.y); hash.Append(v.z); break;
                case AnimationCurve curve:
                    hash.Append((int)curve.preWrapMode);
                    hash.Append((int)curve.postWrapMode);
                    foreach (Keyframe key in curve.keys)
                    {
                        hash.Append(key.time);
                        hash.Append(key.value);
                        hash.Append(key.inTangent);
                        hash.Append(key.outTangent);
                        hash.Append(key.inWeight);
                        hash.Append(key.outWeight);
                        hash.Append((int)key.weightedMode);
                    }
                    break;
                default: hash.Append(value.GetHashCode()); break;
            }
        }
    }
}
