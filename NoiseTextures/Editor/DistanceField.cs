using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace UnityTools.NoiseTextures
{
    /// <summary>
    /// Exact, tileable signed distance fields for a square texture, using the separable Felzenszwalb–Huttenlocher
    /// distance transform (one pass along rows, one along columns). Lines are padded with wrapped pixels so the
    /// field tiles; distances beyond the padding would clip to black or white anyway.
    /// </summary>
    static class DistanceField
    {
        /// <summary>
        /// Replaces one channel of a size × size texture with its signed distance field: noise at or above threshold is
        /// inside. Encoded as 0.5 on the edge, rising to 1 a spread (in pixels) inside and falling to 0 a spread outside.
        /// </summary>
        public static void Apply(NativeArray<float4> pixels, int size, int channel, float threshold, float spreadPixels)
        {
            int count = size * size;
            int pad = math.min(size, (int)math.ceil(spreadPixels) + 2);
            int length = size + 2 * pad;
            // Larger than any real squared distance in the padded grid, but small enough to stay exact in a double.
            double far = 4.0 * length * length + 1.0;

            var toInside = new NativeArray<double>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var toOutside = new NativeArray<double>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var scratchA = new NativeArray<double>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var scratchB = new NativeArray<double>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                new SeedJob
                {
                    pixels = pixels, channel = channel, threshold = threshold, far = far,
                    toInside = toInside, toOutside = toOutside,
                }.Schedule(count, 4096).Complete();

                // Squared distance from every pixel to the nearest inside pixel, then to the nearest outside pixel.
                Transform(toInside, scratchA, size, pad, far);
                Transform(toOutside, scratchB, size, pad, far);

                new EncodeJob
                {
                    pixels = pixels, channel = channel, threshold = threshold, spread = math.max(spreadPixels, 0.5f),
                    toInside = toInside, toOutside = toOutside,
                }.Schedule(count, 4096).Complete();
            }
            finally
            {
                toInside.Dispose();
                toOutside.Dispose();
                scratchA.Dispose();
                scratchB.Dispose();
            }
        }

        /// <summary>
        /// The Liquid Filter: blurs the field (rounding off the creases where it meets itself), pushes it up and down with
        /// noise (lumps and wobbly edges), then settles it into soft terraces. Everything wraps, so it still tiles.
        /// </summary>
        public static void Liquid(NativeArray<float4> pixels, int size, int channel, in NoiseDistanceField settings, float spreadPixels)
        {
            int count = size * size;
            var a = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var b = new NativeArray<float>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                new ExtractJob { pixels = pixels, channel = channel, dst = a }.Schedule(count, 4096).Complete();

                int radius = (int)math.round(settings.smoothing * spreadPixels);
                if (radius > 0)
                {
                    new BlurJob { src = a, dst = b, size = size, radius = radius, rows = true }.Schedule(size, 8).Complete();
                    new BlurJob { src = b, dst = a, size = size, radius = radius, rows = false }.Schedule(size, 8).Complete();
                }

                var noise = NoiseLayer.Create(NoiseType.Perlin, math.max(1, settings.wobbleFrequency), 3, settings.wobbleSeed);
                noise.smoothRange = true; // The wobble was tuned with the smoothed range; keep it independent of the layer default.
                new LiquidJob
                {
                    pixels = pixels, src = a, channel = channel, size = size, noise = noise,
                    wobble = settings.wobble, terraces = settings.terraces, softness = settings.terraceSoftness,
                }.Schedule(count, 1024).Complete();
            }
            finally
            {
                a.Dispose();
                b.Dispose();
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ExtractJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> pixels;
            public int channel;
            [WriteOnly] public NativeArray<float> dst;

            public void Execute(int i) => dst[i] = pixels[i][channel];
        }

        /// <summary>One line of a separable Gaussian blur, wrapped at the texture's edges.</summary>
        [BurstCompile(CompileSynchronously = true)]
        struct BlurJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> src;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<float> dst;
            public int size, radius;
            public bool rows;

            public void Execute(int line)
            {
                var weights = new NativeArray<float>(2 * radius + 1, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                float sigma = math.max(radius * 0.5f, 0.5f), total = 0f;
                for (int k = -radius; k <= radius; k++)
                {
                    float w = math.exp(-(k * k) / (2f * sigma * sigma));
                    weights[k + radius] = w;
                    total += w;
                }

                for (int x = 0; x < size; x++)
                {
                    float sum = 0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int s = ((x + k) % size + size) % size;
                        sum += weights[k + radius] * src[rows ? line * size + s : s * size + line];
                    }
                    dst[rows ? line * size + x : x * size + line] = sum / total;
                }
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct LiquidJob : IJobParallelFor
        {
            public NativeArray<float4> pixels;
            [ReadOnly] public NativeArray<float> src;
            public int channel, size, terraces;
            public NoiseLayer noise;
            public float wobble, softness;

            public void Execute(int i)
            {
                float3 uvw = new float3((i % size + 0.5f) / size, (i / size + 0.5f) / size, 0.5f);
                float v = src[i];
                // Fades out toward 0 so the empty background beyond the spread stays black instead of speckling.
                if (wobble > 0f)
                    v += (Noise.Sample(noise, uvw, new float3(1f, 1f, 0f)) - 0.5f) * 2f * wobble * math.smoothstep(0f, 0.25f, v);

                // Terraces over the whole field, inside and out. The rises sit on the step boundaries, one of which is
                // the 0.5 edge, so the outline doesn't move: plateaus just inside are above 0.5, just outside below it.
                if (terraces > 0)
                {
                    float x = (math.saturate(v) - 0.5f) * 2f * terraces;
                    float boundary = math.round(x), d = x - boundary;
                    // Flat between boundaries; softness 0.5 rolls the whole way from one plateau to the next.
                    float s = math.max(softness, 0.001f);
                    float y = boundary + math.smoothstep(-s, s, d) - 0.5f;
                    v = 0.5f + y / terraces * 0.5f;
                }

                float4 c = pixels[i];
                c[channel] = math.saturate(v);
                pixels[i] = c;
            }
        }

        /// <summary>Squared distance transform of field in place (scratch is the same size, used between the passes).</summary>
        static void Transform(NativeArray<double> field, NativeArray<double> scratch, int size, int pad, double far)
        {
            new LineJob { src = field, dst = scratch, size = size, pad = pad, far = far, rows = true }.Schedule(size, 8).Complete();
            new LineJob { src = scratch, dst = field, size = size, pad = pad, far = far, rows = false }.Schedule(size, 8).Complete();
        }

        [BurstCompile(CompileSynchronously = true)]
        struct SeedJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> pixels;
            public int channel;
            public float threshold;
            public double far;
            [WriteOnly] public NativeArray<double> toInside, toOutside;

            public void Execute(int i)
            {
                bool inside = pixels[i][channel] >= threshold;
                toInside[i] = inside ? 0.0 : far;
                toOutside[i] = inside ? far : 0.0;
            }
        }

        /// <summary>One 1D distance transform along a row or column, wrapped at the texture's edges.</summary>
        [BurstCompile(CompileSynchronously = true)]
        struct LineJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<double> src;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<double> dst;
            public int size, pad;
            public double far;
            public bool rows;

            public void Execute(int line)
            {
                int n = size + 2 * pad;
                var f = new NativeArray<double>(n, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var v = new NativeArray<int>(n, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var z = new NativeArray<double>(n + 1, Allocator.Temp, NativeArrayOptions.UninitializedMemory);

                for (int q = 0; q < n; q++)
                {
                    int x = ((q - pad) % size + size) % size;
                    f[q] = src[Index(line, x)];
                }

                // Lower envelope of the parabolas rooted at each sample (Felzenszwalb & Huttenlocher 2012).
                int k = 0;
                v[0] = 0;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
                for (int q = 1; q < n; q++)
                {
                    double s = Intersect(f, q, v[k]);
                    while (s <= z[k])
                    {
                        k--;
                        s = Intersect(f, q, v[k]);
                    }
                    k++;
                    v[k] = q;
                    z[k] = s;
                    z[k + 1] = double.PositiveInfinity;
                }

                k = 0;
                for (int q = 0; q < n; q++)
                {
                    while (z[k + 1] < q) k++;
                    if (q < pad || q >= pad + size) continue;
                    double d = q - v[k];
                    dst[Index(line, q - pad)] = math.min(d * d + f[v[k]], far);
                }
            }

            int Index(int line, int x) => rows ? line * size + x : x * size + line;

            static double Intersect(NativeArray<double> f, int q, int p)
                => ((f[q] + (double)q * q) - (f[p] + (double)p * p)) / (2.0 * (q - p));
        }

        [BurstCompile(CompileSynchronously = true)]
        struct EncodeJob : IJobParallelFor
        {
            public NativeArray<float4> pixels;
            public int channel;
            public float threshold, spread;
            [ReadOnly] public NativeArray<double> toInside, toOutside;

            public void Execute(int i)
            {
                float4 c = pixels[i];
                bool inside = c[channel] >= threshold;
                // Distances are between pixel centres; the edge sits halfway between an inside and an outside pixel.
                float signedDistance = inside
                    ? -((float)math.sqrt(toOutside[i]) - 0.5f)
                    : (float)math.sqrt(toInside[i]) - 0.5f;
                c[channel] = math.saturate(0.5f - signedDistance / (2f * spread));
                pixels[i] = c;
            }
        }
    }
}
