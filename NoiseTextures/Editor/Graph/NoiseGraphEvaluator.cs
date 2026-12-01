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
    /// Which cell of the texture is being evaluated: a 2D texture is one cell, a flipbook one per frame, a variation
    /// atlas one per variation and a 3D volume one per slice.
    /// </summary>
    internal struct NoiseGraphContext
    {
        public int Size, Depth, Slice;
        public bool Is3D, IsFlipbook;
        /// <summary>0 to 1 over a flipbook's loop, for scrolling and evolving noise. Loop Crossfade also evaluates a frame at Time - 1.</summary>
        public float Time;
        /// <summary>The frame's own 0 to 1 time, which curves read even while Loop Crossfade moves <see cref="Time"/>.</summary>
        public float CurveTime;
        /// <summary>Added to every seed, so each cell of a variation atlas is a fresh variation.</summary>
        public int SeedOffset;

        /// <summary>The z period is scaled by depth / size so features stay round when a volume isn't a cube; 0 in 2D.</summary>
        public float3 Extent => new float3(1f, 1f, Is3D ? (float)Depth / Size : 0f);
        /// <summary>The cell's z: its depth through a volume, or the middle of the single slice in 2D.</summary>
        public float Z => Is3D ? (Slice + 0.5f) / Depth : 0.5f;

        /// <summary>
        /// Added to every seed in cell <paramref name="cell"/> of a variation atlas, so each cell is a fresh variation.
        /// Cell 0 keeps the graph's own seeds, so it matches the Single layout.
        /// </summary>
        public static int CellSeedOffset(int cell) => cell * 7919;

        /// <summary>The context for cell <paramref name="slice"/> of an Output node's texture (a plain 256 texture with no Output).</summary>
        public static NoiseGraphContext For(OutputNode output, int slice)
        {
            if (output == null) return new NoiseGraphContext { Size = 256, Depth = 1 };
            int depth = output.Depth;
            slice = Mathf.Clamp(slice, 0, depth - 1);
            float time = output.IsFlipbook ? (float)slice / depth : 0f;
            return new NoiseGraphContext
            {
                Size = output.Size,
                Depth = depth,
                Slice = slice,
                Is3D = output.Is3D,
                IsFlipbook = output.IsFlipbook,
                Time = time,
                CurveTime = time,
                SeedOffset = output.IsVariationAtlas ? CellSeedOffset(slice) : 0,
            };
        }
    }

    // The operations nodes ask the evaluator for, each a Burst job over one whole-image buffer. The evaluator itself
    // (walking the graph, subgraphs and the cache) is in NoiseGraphEvaluator.Core.cs.
    internal sealed partial class NoiseGraphEvaluator
    {
        public NativeArray<float> Sample(NoiseLayer layer, NativeArray<float3> coords)
        {
            NativeArray<float> output = NewBuffer<float>();
            new SampleJob { layer = layer, coordinates = coords, extent = Context.Extent, time = Context.Time, output = output }.Schedule(Count, 256).Complete();
            return output;
        }

        /// <summary>Layer blended over below, its opacity scaled per pixel by mask.</summary>
        public NativeArray<float> Blend(NativeArray<float> below, NativeArray<float> layer, NoiseBlendMode mode, float opacity, NativeArray<float> mask)
        {
            NativeArray<float> output = NewBuffer<float>();
            new BlendJob { below = below, layer = layer, mask = mask, mode = mode, opacity = opacity, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>Coordinates pushed by up to strength texture widths; through the depth only in a 3D volume, by the same distance.</summary>
        public NativeArray<float3> Warp(NativeArray<float3> coords, NativeArray<float> x, NativeArray<float> y, NativeArray<float> z,
            NativeArray<float> mask, float strength)
        {
            NativeArray<float3> output = NewBuffer<float3>();
            // A volume's z runs over depth / size widths, so the push is divided by that.
            float zScale = Context.Is3D ? 1f / Context.Extent.z : 0f;
            new WarpJob { coordinates = coords, x = x, y = y, z = z, mask = mask, zScale = zScale, strength = strength, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>Coordinates slid by amount × the flipbook's time, so noise sampled with them scrolls over the loop.</summary>
        public NativeArray<float3> Scroll(NativeArray<float3> coords, Vector2 amount)
        {
            NativeArray<float3> output = NewBuffer<float3>();
            new OffsetJob { coordinates = coords, offset = new float3(-amount.x, -amount.y, 0f) * Context.Time, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>Polar coordinates: around the centre on X and outward on Y, for noise laid out in radiating streaks.</summary>
        public NativeArray<float3> Polar(NativeArray<float3> coords, float stretch)
        {
            NativeArray<float3> output = NewBuffer<float3>();
            new PolarJob { coordinates = coords, stretch = stretch, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>1 inside the inner radius, fading to 0 at the outer one (1 reaches the middle of each side).</summary>
        public NativeArray<float> Falloff(NativeArray<float3> coords, float inner, float outer)
        {
            NativeArray<float> output = NewBuffer<float>();
            new FalloffJob { coordinates = coords, inner = inner, outer = math.max(outer, inner + 1e-4f), output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        public NativeArray<float> Remap(NativeArray<float> input, Vector2 range, bool smooth)
        {
            NoiseLayer layer = default;
            layer.remap = range;
            layer.smoothRange = smooth;
            NativeArray<float> output = NewBuffer<float>();
            new RemapJob { input = input, layer = layer, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>A shape's mask, its edge pushed out where edgeNoise is above 0.5 and in where it's below.</summary>
        public NativeArray<float> Shape(NoiseShape shape, NativeArray<float3> coords, NativeArray<float> edgeNoise)
        {
            NativeArray<float> output = NewBuffer<float>();
            new ShapeJob { shape = shape, coordinates = coords, edgeNoise = edgeNoise, output = output }.Schedule(Count, 1024).Complete();
            return output;
        }

        /// <summary>The image as a tileable signed distance field of itself, with the optional Liquid Filter.</summary>
        public NativeArray<float> SignedDistance(NativeArray<float> input, NoiseDistanceField settings)
        {
            // The distance transform works on one channel of an RGBA image.
            NativeArray<float4> pixels = Compose(input, input, input, input);
            float spread = Mathf.Max(settings.spread, 0.002f) * Size;
            DistanceField.Apply(pixels, Size, 0, settings.threshold, spread);
            if (settings.liquidFilter) DistanceField.Liquid(pixels, Size, 0, settings, spread);
            NativeArray<float> output = NewBuffer<float>();
            new RedJob { input = pixels, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        public NativeArray<float4> Compose(NativeArray<float> r, NativeArray<float> g, NativeArray<float> b, NativeArray<float> a)
        {
            NativeArray<float4> output = NewBuffer<float4>();
            new ComposeJob { r = r, g = g, b = b, a = a, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct PlainCoordinatesJob : IJobParallelFor
        {
            public int size;
            public float z;
            [WriteOnly] public NativeArray<float3> output;

            // Pixel centres, row 0 at the bottom like Texture2D.
            public void Execute(int i) => output[i] = new float3((i % size + 0.5f) / size, (i / size + 0.5f) / size, z);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct FillJob : IJobParallelFor
        {
            public float value;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = value;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct SampleJob : IJobParallelFor
        {
            public NoiseLayer layer;
            public float3 extent;
            public float time;
            [ReadOnly] public NativeArray<float3> coordinates;
            [WriteOnly] public NativeArray<float> output;

            public void Execute(int i) => output[i] = Noise.Sample(layer, coordinates[i], extent, time);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct BlendJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> below, layer, mask;
            public NoiseBlendMode mode;
            public float opacity;
            [WriteOnly] public NativeArray<float> output;

            public void Execute(int i) => output[i] = Noise.Blend(below[i], layer[i], mode, opacity * mask[i]);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct WarpJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> coordinates;
            [ReadOnly] public NativeArray<float> x, y, z, mask;
            public float strength, zScale;
            [WriteOnly] public NativeArray<float3> output;

            public void Execute(int i)
                => output[i] = coordinates[i] + new float3(x[i] * 2f - 1f, y[i] * 2f - 1f, (z[i] * 2f - 1f) * zScale) * (strength * mask[i]);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct OffsetJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> coordinates;
            public float3 offset;
            [WriteOnly] public NativeArray<float3> output;
            public void Execute(int i) => output[i] = coordinates[i] + offset;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct PolarJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> coordinates;
            public float stretch;
            [WriteOnly] public NativeArray<float3> output;
            public void Execute(int i) => output[i] = Noise.Polar(coordinates[i], stretch);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct FalloffJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float3> coordinates;
            public float inner, outer;
            [WriteOnly] public NativeArray<float> output;
            // z is 0.5 in 2D, so this is the distance in the plane; in a volume it's spherical.
            public void Execute(int i) => output[i] = 1f - math.smoothstep(inner, outer, math.length(coordinates[i] * 2f - 1f));
        }

        [BurstCompile(CompileSynchronously = true)]
        struct RemapJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> input;
            public NoiseLayer layer;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = Noise.Remap(layer, input[i]);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ShapeJob : IJobParallelFor
        {
            public NoiseShape shape;
            [ReadOnly] public NativeArray<float3> coordinates;
            [ReadOnly] public NativeArray<float> edgeNoise;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = Shapes.Mask(shape, coordinates[i], edgeNoise[i]);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ComposeJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> r, g, b, a;
            [WriteOnly] public NativeArray<float4> output;
            public void Execute(int i) => output[i] = new float4(r[i], g[i], b[i], a[i]);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct RedJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> input;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = input[i].x;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct LerpJob : IJobParallelFor
        {
            public NativeArray<float4> pixels;
            [ReadOnly] public NativeArray<float4> other;
            public float weight;
            public void Execute(int i) => pixels[i] = math.lerp(pixels[i], other[i], weight);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ScaleJob : IJobParallelFor
        {
            public NativeArray<float4> pixels;
            public float scale;
            public void Execute(int i) => pixels[i] *= scale;
        }
    }
}
