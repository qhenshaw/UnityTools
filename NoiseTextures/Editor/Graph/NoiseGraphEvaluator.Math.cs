using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>How a Remap node maps its input to its output. New modes go at the end so saved graphs keep theirs.</summary>
    public enum NoiseRemapMode
    {
        MinMax,
        Curve,
    }

    /// <summary>What a Math or Number Math node does with A and B. New operations go at the end so saved graphs keep theirs.</summary>
    public enum NoiseMathOperation { Add, Subtract, Multiply, Divide, Min, Max, Power, Difference, Average }

    // The evaluator's operations for the maths, blur, normal map and flow map nodes.
    internal sealed partial class NoiseGraphEvaluator
    {
        /// <summary>One operation on two numbers. Dividing by zero gives 0, and Power treats a negative A as 0.</summary>
        public static float Apply(NoiseMathOperation operation, float a, float b)
        {
            switch (operation)
            {
                case NoiseMathOperation.Subtract: return a - b;
                case NoiseMathOperation.Multiply: return a * b;
                case NoiseMathOperation.Divide: return math.abs(b) > 1e-9f ? a / b : 0f;
                case NoiseMathOperation.Min: return math.min(a, b);
                case NoiseMathOperation.Max: return math.max(a, b);
                case NoiseMathOperation.Power: return math.pow(math.max(a, 0f), b);
                case NoiseMathOperation.Difference: return math.abs(a - b);
                case NoiseMathOperation.Average: return (a + b) * 0.5f;
                default: return a + b;
            }
        }

        /// <summary>The operation applied per pixel, optionally clamped to 0-1.</summary>
        public NativeArray<float> Math(NativeArray<float> a, NativeArray<float> b, NoiseMathOperation operation, bool clamp)
        {
            NativeArray<float> output = NewBuffer<float>();
            new MathJob { a = a, b = b, operation = operation, clamp = clamp, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>Each pixel as scale × value + offset, limited to min..max: Invert is -1 and 1, Clamp is 1 and 0.</summary>
        public NativeArray<float> Linear(NativeArray<float> input, float scale, float offset, float min, float max)
        {
            NativeArray<float> output = NewBuffer<float>();
            new LinearJob { input = input, scale = scale, offset = offset, min = min, max = max, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>How many points a curve is sampled at for <see cref="CurveRemap"/>; far finer than a 16-bit texture can show.</summary>
        const int CurveSamples = 4096;

        /// <summary>
        /// Each pixel stretched so Min is 0 and Max is 1 (Min = Max steps from one to the other at Min), clamped to that,
        /// then looked up on the curve. The curve is sampled into a table first, since a curve can't be read in a Burst job.
        /// </summary>
        public NativeArray<float> CurveRemap(NativeArray<float> input, Vector2 range, AnimationCurve curve)
        {
            var table = new NativeArray<float>(CurveSamples, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < CurveSamples; i++) table[i] = curve.Evaluate(i / (float)(CurveSamples - 1));
            NativeArray<float> output = NewBuffer<float>();
            new CurveRemapJob { input = input, table = table, lo = range.x, hi = range.y, output = output }.Schedule(Count, 4096).Complete();
            table.Dispose();
            return output;
        }

        /// <summary>A Gaussian blur that wraps round the edges, so a tileable image stays tileable. radius is in pixels.</summary>
        public NativeArray<float> Blur(NativeArray<float> input, float radius)
        {
            int reach = Mathf.Min(Mathf.CeilToInt(radius), Size);
            if (reach < 1) return input;
            // The radius is two standard deviations, so the kernel's edge is already faint.
            float sigma = Mathf.Max(radius * 0.5f, 0.01f);
            var weights = new NativeArray<float>(reach * 2 + 1, Allocator.TempJob);
            float total = 0f;
            for (int k = -reach; k <= reach; k++)
            {
                weights[k + reach] = Mathf.Exp(-(k * k) / (2f * sigma * sigma));
                total += weights[k + reach];
            }
            for (int k = 0; k < weights.Length; k++) weights[k] /= total;

            NativeArray<float> across = NewBuffer<float>();
            NativeArray<float> output = NewBuffer<float>();
            new BlurJob { input = input, weights = weights, size = Size, reach = reach, step = new int2(1, 0), output = across }.Schedule(Count, 1024).Complete();
            new BlurJob { input = across, weights = weights, size = Size, reach = reach, step = new int2(0, 1), output = output }.Schedule(Count, 1024).Complete();
            weights.Dispose();
            return output;
        }

        /// <summary>One channel of an RGBA image.</summary>
        public NativeArray<float> Channel(NativeArray<float4> pixels, int channel)
        {
            NativeArray<float> output = NewBuffer<float>();
            new ChannelJob { input = pixels, channel = channel, output = output }.Schedule(Count, 4096).Complete();
            return output;
        }

        /// <summary>
        /// The tangent-space normal map of a height image, as Bake Normal Map writes it: X, Y and Z each packed into
        /// 0-1. height is white above black as a fraction of the width; negative inverts it.
        /// </summary>
        public (NativeArray<float> x, NativeArray<float> y, NativeArray<float> z) Normals(NativeArray<float> heights, float height, bool flipGreen)
        {
            NativeArray<float4> normals = NoiseTextureGenerator.GenerateNormals(Compose(heights, heights, heights, heights), Size, 1, 1, 0, height, flipGreen, Allocator.TempJob);
            Own(normals);
            return (Channel(normals, 0), Channel(normals, 1), Channel(normals, 2));
        }

        /// <summary>
        /// The 2D curl flow of an image, X and Y each packed into 0-1 (0.5 is still), scaled so this cell's strongest
        /// flow has length 1.
        /// </summary>
        public (NativeArray<float> x, NativeArray<float> y) Flow(NativeArray<float> heights, bool reverse)
        {
            NativeArray<float4> flow = NoiseTextureGenerator.GenerateFlow(Compose(heights, heights, heights, heights), Size, 1, 1, 1, false, false, 0, reverse, Allocator.TempJob);
            Own(flow);
            NoiseTextureGenerator.PackFlow(flow, false);
            return (Channel(flow, 0), Channel(flow, 1));
        }

        [BurstCompile(CompileSynchronously = true)]
        struct MathJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> a, b;
            public NoiseMathOperation operation;
            public bool clamp;
            [WriteOnly] public NativeArray<float> output;

            public void Execute(int i)
            {
                float value = Apply(operation, a[i], b[i]);
                output[i] = clamp ? math.saturate(value) : value;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct LinearJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> input;
            public float scale, offset, min, max;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = math.clamp(input[i] * scale + offset, min, max);
        }

        [BurstCompile(CompileSynchronously = true)]
        struct CurveRemapJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> input, table;
            public float lo, hi;
            [WriteOnly] public NativeArray<float> output;

            public void Execute(int i)
            {
                float v = input[i];
                // The same stretch as the MinMax remap (Noise.Remap), before any easing.
                float t = math.saturate(math.abs(hi - lo) < 1e-5f ? math.step(lo, v) : (v - lo) / (hi - lo));
                float position = t * (table.Length - 1);
                int below = math.min((int)position, table.Length - 2);
                output[i] = math.lerp(table[below], table[below + 1], position - below);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct BlurJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> input, weights;
            public int size, reach;
            public int2 step;
            [WriteOnly] public NativeArray<float> output;

            public void Execute(int i)
            {
                int x = i % size, y = i / size;
                float sum = 0f;
                for (int k = -reach; k <= reach; k++)
                {
                    // reach is at most size, so one added size is enough to keep the remainder positive.
                    int sx = (x + k * step.x + size) % size, sy = (y + k * step.y + size) % size;
                    sum += input[sy * size + sx] * weights[k + reach];
                }
                output[i] = sum;
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ChannelJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> input;
            public int channel;
            [WriteOnly] public NativeArray<float> output;
            public void Execute(int i) => output[i] = input[i][channel];
        }
    }
}
