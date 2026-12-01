using System.IO;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace UnityTools.NoiseTextures
{
    /// <summary>
    /// The image code shared by the noise graph: PNG and EXR encoding, normal and flow maps, preview conversion, and
    /// (below) the shape masks and the seeded, tileable noise itself.
    /// </summary>
    public static class NoiseTextureGenerator
    {
        /// <summary>A PNG of the first 1 (gray), 3 (RGB) or 4 (RGBA) channels, at 8 or 16 bits per channel.</summary>
        internal static byte[] EncodePng(NativeArray<float4> data, uint w, uint h, int channels, bool sixteen)
        {
            int count = data.Length * channels;
            if (sixteen)
            {
                var values = new NativeArray<ushort>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                try
                {
                    new ToUShortJob { src = data, dst = values, channels = channels }.Schedule(data.Length, 4096).Complete();
                    // Unity's encoder writes 16 bits for gray only; colour would quietly come out 8-bit.
                    if (channels > 1) return Png16Writer.Encode(values, (int)w, (int)h, channels);
                    using var png = ImageConversion.EncodeNativeArrayToPNG(values, GraphicsFormat.R16_UNorm, w, h);
                    return png.ToArray();
                }
                finally
                {
                    values.Dispose();
                }
            }
            else
            {
                var values = new NativeArray<byte>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                try
                {
                    new ToByteJob { src = data, dst = values, channels = channels }.Schedule(data.Length, 4096).Complete();
                    var format = channels == 1 ? GraphicsFormat.R8_UNorm
                        : channels == 3 ? GraphicsFormat.R8G8B8_UNorm : GraphicsFormat.R8G8B8A8_UNorm;
                    using var png = ImageConversion.EncodeNativeArrayToPNG(values, format, w, h);
                    return png.ToArray();
                }
                finally
                {
                    values.Dispose();
                }
            }
        }

        /// <summary>A ZIP-compressed EXR of the first channel (channels 1) or all four, stored as 32-bit float or 16-bit half.</summary>
        internal static byte[] EncodeExr(NativeArray<float4> data, uint w, uint h, int channels, bool half)
        {
            var flags = Texture2D.EXRFlags.CompressZIP | (half ? Texture2D.EXRFlags.None : Texture2D.EXRFlags.OutputAsFloat);
            if (channels == 4)
            {
                using var rgba = ImageConversion.EncodeNativeArrayToEXR(data, GraphicsFormat.R32G32B32A32_SFloat, w, h, 0, flags);
                return rgba.ToArray();
            }
            var red = new NativeArray<float>(data.Length, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                new RedJob { src = data, dst = red }.Schedule(data.Length, 4096).Complete();
                using var exr = ImageConversion.EncodeNativeArrayToEXR(red, GraphicsFormat.R32_SFloat, w, h, 0, flags);
                return exr.ToArray();
            }
            finally
            {
                red.Dispose();
            }
        }

        /// <summary>
        /// A curl flow field of an image (an atlas of columns × rows cells, depth of them in use), signed and scaled so
        /// the longest vector is 1. 2D: the curl of one channel, (d/dy, -d/dx), each cell wrapping on itself like
        /// normal maps. 3D: the curl of a vector potential, R, G and B when rgb is set or the one channel read at three
        /// offsets in X and Y, wrapping through the depth too.
        /// </summary>
        internal static NativeArray<float4> GenerateFlow(NativeArray<float4> heights, int size, int columns, int rows, int depth,
            bool is3D, bool rgb, int channel, bool reverse, Allocator allocator)
        {
            var flow = new NativeArray<float4>(heights.Length, allocator, NativeArrayOptions.UninitializedMemory);
            new FlowJob
            {
                heights = heights, flow = flow, size = size, columns = columns, rows = rows, depth = depth,
                is3D = is3D, rgb = rgb, channel = channel, sign = reverse ? -1f : 1f,
                offsetB = new int2(size * 37 / 100, size * 61 / 100),
                offsetC = new int2(size * 71 / 100, size * 13 / 100),
            }.Schedule(heights.Length, 4096).Complete();

            var longest = new NativeArray<float>(1, Allocator.TempJob);
            new LongestJob { flow = flow, longest = longest }.Schedule().Complete();
            float scale = longest[0] > 1e-12f ? 1f / longest[0] : 0f;
            longest.Dispose();
            new ScaleFlowJob { flow = flow, scale = scale }.Schedule(flow.Length, 4096).Complete();
            return flow;
        }

        /// <summary>Packs a signed flow field into 0-1 (0.5 is still), as a PNG stores it.</summary>
        internal static void PackFlow(NativeArray<float4> flow, bool is3D)
            => new PackFlowJob { flow = flow, is3D = is3D }.Schedule(flow.Length, 4096).Complete();

        /// <summary>
        /// A tangent-space normal map of heights (one channel of an atlas of columns × rows cells, each size × size),
        /// encoded 0-1 like a normal map texture. Each cell wraps on itself, so frames tile and never bleed into each
        /// other. height is white above black as a fraction of a cell's width; negative inverts it.
        /// </summary>
        internal static NativeArray<float4> GenerateNormals(NativeArray<float4> heights, int size, int columns, int rows,
            int channel, float height, bool flipGreen, Allocator allocator)
        {
            var normals = new NativeArray<float4>(heights.Length, allocator, NativeArrayOptions.UninitializedMemory);
            new NormalJob
            {
                heights = heights, normals = normals, size = size, columns = columns, rows = rows,
                channel = channel, height = height, flipGreen = flipGreen,
            }.Schedule(heights.Length, 4096).Complete();
            return normals;
        }

        [BurstCompile(CompileSynchronously = true)]
        struct FlowJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> heights;
            [WriteOnly] public NativeArray<float4> flow;
            public int size, columns, rows, depth, channel;
            public bool is3D, rgb;
            public float sign;
            public int2 offsetB, offsetC;

            public void Execute(int i)
            {
                int width = size * columns;
                int px = i % width, py = i / width;
                int col = px / size, rowFromBottom = py / size;
                int x = px - col * size, y = py - rowFromBottom * size;
                int z = (rows - 1 - rowFromBottom) * columns + col;

                float3 v;
                if (!is3D)
                {
                    // Rows run bottom to top, so +y is up: (d/dy, -d/dx) circles bright spots anticlockwise.
                    float dx = (H(channel, x + 1, y, z) - H(channel, x - 1, y, z)) * 0.5f;
                    float dy = (H(channel, x, y + 1, z) - H(channel, x, y - 1, z)) * 0.5f;
                    v = new float3(dy, -dx, 0f);
                }
                else
                {
                    // curl (A, B, C) = (dC/dy - dB/dz, dA/dz - dC/dx, dB/dx - dA/dy)
                    float dCdy = (P(2, x, y + 1, z) - P(2, x, y - 1, z)) * 0.5f;
                    float dBdz = (P(1, x, y, z + 1) - P(1, x, y, z - 1)) * 0.5f;
                    float dAdz = (P(0, x, y, z + 1) - P(0, x, y, z - 1)) * 0.5f;
                    float dCdx = (P(2, x + 1, y, z) - P(2, x - 1, y, z)) * 0.5f;
                    float dBdx = (P(1, x + 1, y, z) - P(1, x - 1, y, z)) * 0.5f;
                    float dAdy = (P(0, x, y + 1, z) - P(0, x, y - 1, z)) * 0.5f;
                    v = new float3(dCdy - dBdz, dAdz - dCdx, dBdx - dAdy);
                }
                flow[i] = new float4(v * sign, 1f);
            }

            /// <summary>Component k of the 3D vector potential: R, G or B in RGBA mode, else the one channel shifted in X and Y.</summary>
            float P(int k, int x, int y, int z)
            {
                if (rgb) return H(k, x, y, z);
                int2 o = k == 0 ? int2.zero : k == 1 ? offsetB : offsetC;
                return H(0, x + o.x, y + o.y, z);
            }

            /// <summary>
            /// One channel at (x, y) of cell z, wrapping inside the cell. In 3D z wraps through the depth (the slices);
            /// a 2D cell is a flipbook frame, so z never changes there.
            /// </summary>
            float H(int c, int x, int y, int z)
            {
                x = (x % size + size) % size;
                y = (y % size + size) % size;
                z = (z % depth + depth) % depth;
                int col = z % columns, rowFromTop = z / columns;
                return heights[((rows - 1 - rowFromTop) * size + y) * size * columns + col * size + x][c];
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct LongestJob : IJob
        {
            [ReadOnly] public NativeArray<float4> flow;
            public NativeArray<float> longest;

            public void Execute()
            {
                float m = 0f;
                for (int i = 0; i < flow.Length; i++) m = math.max(m, math.lengthsq(flow[i].xyz));
                longest[0] = math.sqrt(m);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct ScaleFlowJob : IJobParallelFor
        {
            public NativeArray<float4> flow;
            public float scale;
            public void Execute(int i) => flow[i] = new float4(flow[i].xyz * scale, 1f);
        }

        /// <summary>-1..1 to 0..1, so 0.5 is still. 2D leaves B at 0, since it holds no direction.</summary>
        [BurstCompile(CompileSynchronously = true)]
        struct PackFlowJob : IJobParallelFor
        {
            public NativeArray<float4> flow;
            public bool is3D;

            public void Execute(int i)
            {
                float3 v = flow[i].xyz * 0.5f + 0.5f;
                if (!is3D) v.z = 0f;
                flow[i] = new float4(v, 1f);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct NormalJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> heights;
            [WriteOnly] public NativeArray<float4> normals;
            public int size, columns, rows, channel;
            /// <summary>Height of white above black, as a fraction of a cell's width. Negative inverts it (Flip).</summary>
            public float height;
            public bool flipGreen;
            public void Execute(int i)
            {
                int width = size * columns;
                int px = i % width, py = i / width;
                int cellX = px / size * size, cellY = py / size * size;
                int x = px - cellX, y = py - cellY;

                // Sobel slopes, per pixel. Rows run bottom to top, so +y is up the texture (OpenGL's green).
                float tl = H(cellX, cellY, x - 1, y + 1), t = H(cellX, cellY, x, y + 1), tr = H(cellX, cellY, x + 1, y + 1);
                float l = H(cellX, cellY, x - 1, y), r = H(cellX, cellY, x + 1, y);
                float bl = H(cellX, cellY, x - 1, y - 1), b = H(cellX, cellY, x, y - 1), br = H(cellX, cellY, x + 1, y - 1);
                float dx = (tr + 2f * r + br - tl - 2f * l - bl) / 8f;
                float dy = (tl + 2f * t + tr - bl - 2f * b - br) / 8f;

                // Per-pixel slope × pixels per width × height (in widths) is the true slope, so any size looks the same.
                float scale = height * size;
                float3 n = math.normalize(new float3(-dx * scale, -dy * scale, 1f));
                if (flipGreen) n.y = -n.y;
                normals[i] = new float4(n * 0.5f + 0.5f, 1f);
            }

            /// <summary>Height at (x, y) within the cell whose bottom-left pixel is (cellX, cellY), wrapping inside that cell.</summary>
            float H(int cellX, int cellY, int x, int y)
            {
                x = (x % size + size) % size;
                y = (y % size + size) % size;
                return math.saturate(heights[(cellY + y) * size * columns + cellX + x][channel]);
            }
        }

        /// <summary>
        /// Converts noise to opaque preview pixels for an sRGB preview texture, which shows values as they're stored.
        /// channel 0-3 shows that channel as grayscale; -1 shows RGB. Values below clip show as black, like alpha
        /// clipping in a shader; 0 shows everything. encode shows the values as a linear texture would look on screen
        /// (brighter), for noise that shaders read as linear.
        /// </summary>
        public static void ToPreview(NativeArray<float4> src, NativeArray<Color32> dst, int channel, float clip = 0f, bool encode = false)
            => new PreviewJob { src = src, dst = dst, channel = channel, clip = clip, encode = encode }.Schedule(src.Length, 4096).Complete();

        static float3 LinearToSrgb(float3 c)
            => math.select(1.055f * math.pow(c, 1f / 2.4f) - 0.055f, c * 12.92f, c <= 0.0031308f);

        static float3 SrgbToLinear(float3 c)
            => math.select(math.pow((c + 0.055f) / 1.055f, 2.4f), c / 12.92f, c <= 0.04045f);

        /// <summary>The colour channels from sRGB to linear, as a GPU decodes an sRGB texture; alpha stays as it is.</summary>
        [BurstCompile(CompileSynchronously = true)]
        internal struct SrgbToLinearJob : IJobParallelFor
        {
            public NativeArray<float4> pixels;

            public void Execute(int i)
            {
                float4 p = math.saturate(pixels[i]);
                pixels[i] = new float4(SrgbToLinear(p.xyz), p.w);
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct PreviewJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> src;
            [WriteOnly] public NativeArray<Color32> dst;
            public int channel;
            public float clip;
            public bool encode;

            public void Execute(int i)
            {
                float4 c = math.saturate(src[i]);
                float3 rgb = channel >= 0 ? (float3)c[channel] : c.xyz;
                if (clip > 0f) rgb = math.select(rgb, 0f, rgb < clip);
                if (encode) rgb = LinearToSrgb(rgb);
                var b = (uint3)math.round(rgb * 255f);
                dst[i] = new Color32((byte)b.x, (byte)b.y, (byte)b.z, 255);
            }
        }

        /// <summary>8 bits per channel: the first 1, 3 or 4 channels, interleaved.</summary>
        [BurstCompile(CompileSynchronously = true)]
        struct ToByteJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> src;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<byte> dst;
            public int channels;

            public void Execute(int i)
            {
                var c = (uint4)math.round(math.saturate(src[i]) * 255f);
                for (int k = 0; k < channels; k++) dst[i * channels + k] = (byte)c[k];
            }
        }

        /// <summary>16 bits per channel: the first 1, 3 or 4 channels, interleaved.</summary>
        [BurstCompile(CompileSynchronously = true)]
        struct ToUShortJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> src;
            [WriteOnly, NativeDisableParallelForRestriction] public NativeArray<ushort> dst;
            public int channels;

            public void Execute(int i)
            {
                var c = (uint4)math.round(math.saturate(src[i]) * 65535f);
                for (int k = 0; k < channels; k++) dst[i * channels + k] = (ushort)c[k];
            }
        }

        [BurstCompile(CompileSynchronously = true)]
        struct RedJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float4> src;
            [WriteOnly] public NativeArray<float> dst;
            public void Execute(int i) => dst[i] = src[i].x;
        }
    }

    /// <summary>Signed distance shapes with a noise-displaced edge, for 2D texture and 3D volume masks.</summary>
    static class Shapes
    {
        /// <summary>The mask with its edge noise's value at uvw already worked out (0.5 pushes the edge nowhere), as the noise graph supplies it.</summary>
        public static float Mask(in NoiseShape sp, float3 uvw, float n)
        {
            // Volume space from -1 to 1 on each axis, centred.
            float3 q = uvw * 2f - 1f;
            if (sp.type2D == Shape2DType.LinearGradient || sp.type2D == Shape2DType.RadialGradient)
                return Gradient(sp, q.xy, n);
            bool flat = sp.type2D != Shape2DType.None;
            float3 size = flat ? new float3(sp.size2D, 1f) : (float3)sp.size;
            float d = flat ? Distance2D(sp, q.xy, size.xy) : Distance(sp, q, size);

            if (sp.flattenBottom > 0f)
            {
                float cut = math.lerp(-size.y, 0f, sp.flattenBottom);
                d = math.max(d, cut - q.y);
            }

            // Push the surface out where the noise is bright and in where it is dark.
            d -= (n - 0.5f) * 2f * sp.edgeNoiseStrength;

            return sp.edgeSoftness > 0f ? 1f - math.smoothstep(-sp.edgeSoftness, sp.edgeSoftness, d) : (d <= 0f ? 1f : 0f);
        }

        /// <summary>A 0-1 ramp (no hard edge), warped by the edge noise.</summary>
        static float Gradient(in NoiseShape sp, float2 q, float n)
        {
            float t;
            if (sp.type2D == Shape2DType.LinearGradient)
            {
                // -1 to 1 across the texture along the angle, scaled so the corners still reach 0 and 1.
                float a = math.radians(sp.angle);
                float2 dir = new float2(math.cos(a), math.sin(a));
                t = math.dot(q, dir) / (math.abs(dir.x) + math.abs(dir.y)) * 0.5f + 0.5f;
            }
            else
            {
                // 1 at the centre, 0 at the Size radius.
                t = 1f - math.length(q / math.max(sp.size2D, 0.01f));
            }

            t += (n - 0.5f) * 2f * sp.edgeNoiseStrength;
            return math.saturate(t);
        }

        static float Distance2D(in NoiseShape sp, float2 q, float2 size)
        {
            switch (sp.type2D)
            {
                case Shape2DType.Box:
                {
                    float r = sp.roundness * math.cmin(size);
                    float2 b = math.abs(q) - (size - r);
                    return math.length(math.max(b, 0f)) + math.min(math.cmax(b), 0f) - r;
                }
                case Shape2DType.Ring:
                {
                    // Size is the outer radius; the band runs inward by Thickness × radius.
                    float outer = math.cmin(size);
                    float half = outer * 0.5f * sp.thickness;
                    float radial = (math.length(q / size) - 1f) * outer;
                    return math.abs(radial + half) - half;
                }
                default:
                {
                    // Circle, stretched to an ellipse by unequal sizes (same approximate distance as the ellipsoid).
                    float k0 = math.length(q / size);
                    float k1 = math.length(q / (size * size));
                    return k1 > 1e-6f ? k0 * (k0 - 1f) / k1 : -math.cmin(size);
                }
            }
        }

        static float Distance(in NoiseShape sp, float3 q, float3 size)
        {
            switch (sp.type)
            {
                case ShapeType.Box:
                {
                    float r = sp.roundness * math.cmin(size);
                    float3 b = math.abs(q) - (size - r);
                    return math.length(math.max(b, 0f)) + math.min(math.cmax(b), 0f) - r;
                }
                case ShapeType.Cylinder:
                {
                    // Upright (Y axis), with an elliptical cross-section from size X and Z.
                    float minRadius = math.min(size.x, size.z);
                    float r = sp.roundness * math.min(minRadius, size.y);
                    float radial = (math.length(q.xz / size.xz) - 1f) * minRadius;
                    float2 e = new float2(radial + r, math.abs(q.y) - size.y + r);
                    return math.length(math.max(e, 0f)) + math.min(math.cmax(e), 0f) - r;
                }
                case ShapeType.Torus:
                {
                    // Flat ring in the XZ plane. Size X/Z is the outer radius; the tube is round.
                    float outer = math.min(size.x, size.z);
                    float tube = outer * 0.5f * sp.thickness;
                    float ring = math.length(q.xz / size.xz) * outer - (outer - tube);
                    return math.length(new float2(ring, q.y)) - tube;
                }
                default:
                {
                    // Ellipsoid (an approximate distance that stays accurate near the surface).
                    float k0 = math.length(q / size);
                    float k1 = math.length(q / (size * size));
                    return k1 > 1e-6f ? k0 * (k0 - 1f) / k1 : -math.cmin(size);
                }
            }
        }
    }

    /// <summary>Seeded, periodic noise. Every basis takes an integer period per axis so the result tiles.</summary>
    static class Noise
    {
        /// <summary>
        /// Samples the layer slid by its Scroll × time and evolved by its Evolve × time (0-1 over a flipbook loop).
        /// Whole-number scrolls and evolves end where they began, so they loop.
        /// </summary>
        public static float Sample(in NoiseLayer layer, float3 uvw, float3 extent, float time)
            => Remap(layer, SampleRaw(layer, uvw, extent, time));

        /// <summary>The layer's noise (laid out, scrolled, evolved and inverted) before its Remap, for steps that go in between.</summary>
        public static float SampleRaw(in NoiseLayer layer, float3 uvw, float3 extent, float time)
        {
            if (layer.radialLayout && extent.z == 0f) uvw = Polar(uvw, layer.radialStretch);
            uvw.xy -= new float2(layer.scroll.x, layer.scroll.y) * time;
            return Raw(layer, uvw, extent, time);
        }

        /// <summary>Min to black, Max to white (Min = Max is a hard threshold), optionally eased with a smoothstep.</summary>
        public static float Remap(in NoiseLayer layer, float v)
        {
            float lo = layer.remap.x, hi = layer.remap.y;
            v = math.abs(hi - lo) < 1e-5f ? math.step(lo, v) : (v - lo) / (hi - lo);
            v = math.saturate(v);
            return layer.smoothRange ? v * v * (3f - 2f * v) : v;
        }

        /// <summary>
        /// Polar coordinates for a 2D point: around the centre on X (one full turn is one tile, so it wraps seamlessly)
        /// and outward on Y, squashed by stretch so features become long and thin along the radius.
        /// </summary>
        public static float3 Polar(float3 uvw, float stretch)
        {
            float2 q = uvw.xy * 2f - 1f;
            float around = math.atan2(q.y, q.x) / (2f * math.PI) + 0.5f;
            return new float3(around, math.length(q) / math.max(stretch, 1f), 0.5f);
        }

        public static float Sample(in NoiseLayer layer, float3 uvw, float3 extent) => Remap(layer, Raw(layer, uvw, extent, 0f));

        static float Raw(in NoiseLayer layer, float3 uvw, float3 extent, float time)
        {
            float v;
            if (layer.type == NoiseType.PerlinWorley)
            {
                float perlin = Fractal(layer, NoiseType.Perlin, uvw, extent, time);
                // Three octaves of inverted Worley F1, weighted as in common cloud-noise setups.
                float worley = 0f;
                int baseX = Period(layer.frequency, extent).x;
                for (int o = 0; o < 3; o++)
                {
                    int3 period = Period(layer.frequency * (1 << o), extent);
                    float3 p = uvw * period;
                    Evolve(layer, extent, time, baseX, ref period, ref p);
                    float f1 = Worley(p, period, Seed(layer.seed + 7919, o), 1f, WorleyMode.F1);
                    worley += (1f - f1) * (o == 0 ? 0.625f : o == 1 ? 0.25f : 0.125f);
                }
                v = (perlin - worley + 1f) / (2f - worley);
            }
            else if (layer.type == NoiseType.Warped)
            {
                v = Fractal(layer, NoiseType.Perlin, uvw + WarpPush(layer, uvw, extent, time), extent, time);
            }
            else
            {
                v = Fractal(layer, layer.type, uvw, extent, time);
            }

            return layer.invert ? 1f - v : v;
        }

        /// <summary>
        /// Warped noise's offset: plain FBM Perlin with offset seeds, one per axis (no z push in 2D), centred on 0 and
        /// scaled to Warp Amount cells of the base pattern. The inner noise tiles, so the warped result does too.
        /// </summary>
        static float3 WarpPush(in NoiseLayer layer, float3 uvw, float3 extent, float time)
        {
            NoiseLayer inner = layer;
            inner.fractal = FractalType.FBM;
            float3 q = 0.5f;
            inner.seed = layer.seed + 1013;
            q.x = Fractal(inner, NoiseType.Perlin, uvw, extent, time);
            inner.seed = layer.seed + 2027;
            q.y = Fractal(inner, NoiseType.Perlin, uvw, extent, time);
            if (extent.z != 0f)
            {
                inner.seed = layer.seed + 3041;
                q.z = Fractal(inner, NoiseType.Perlin, uvw, extent, time);
            }
            // One cell is 1 / frequency of the texture across, and 1 / (frequency × extent.z) through a 3D volume's depth.
            float cell = 1f / math.max(1f, layer.frequency);
            float3 scale = new float3(cell, cell, extent.z != 0f ? cell / extent.z : 0f);
            return (q * 2f - 1f) * layer.warpAmount * scale;
        }

        /// <summary>Photoshop-style blend of layer over below, faded in by opacity.</summary>
        public static float Blend(float below, float layer, NoiseBlendMode mode, float opacity)
        {
            float a = below, b = layer;
            float blended = mode switch
            {
                NoiseBlendMode.Add => a + b,
                NoiseBlendMode.Subtract => a - b,
                NoiseBlendMode.Multiply => a * b,
                NoiseBlendMode.Screen => 1f - (1f - a) * (1f - b),
                NoiseBlendMode.Overlay => a < 0.5f ? 2f * a * b : 1f - 2f * (1f - a) * (1f - b),
                NoiseBlendMode.SoftLight => (1f - 2f * b) * a * a + 2f * b * a,
                NoiseBlendMode.Darken => math.min(a, b),
                NoiseBlendMode.Lighten => math.max(a, b),
                NoiseBlendMode.Difference => math.abs(a - b),
                _ => b,
            };
            return math.saturate(math.lerp(a, math.saturate(blended), math.saturate(opacity)));
        }

        static float Fractal(in NoiseLayer layer, NoiseType type, float3 uvw, float3 extent, float time)
        {
            float sum = 0f, ampSum = 0f, amp = 1f;
            int octaves = math.max(1, layer.octaves);
            int baseX = Period(layer.frequency, extent).x;
            for (int o = 0; o < octaves; o++)
            {
                int3 period = Period(layer.frequency * math.pow(math.max(1f, layer.lacunarity), o), extent);
                float3 p = uvw * period;
                Evolve(layer, extent, time, baseX, ref period, ref p);
                uint seed = Seed(layer.seed, o);

                float n = type switch
                {
                    NoiseType.Value => Value(p, period, seed),
                    NoiseType.Worley => Worley(p, period, seed, layer.jitter, layer.worleyMode),
                    NoiseType.Simplex => extent.z == 0f ? Simplex2D(p, period, seed) : Simplex(p, period, seed),
                    _ => Perlin(p, period, seed),
                };

                if (layer.fractal == FractalType.Ridged)
                {
                    n = 1f - math.abs(n * 2f - 1f);
                    n *= n;
                }
                else if (layer.fractal == FractalType.Billow)
                {
                    n = math.abs(n * 2f - 1f);
                }

                sum += n * amp;
                ampSum += amp;
                amp *= layer.gain;
            }
            return ampSum > 0f ? sum / ampSum : 0f;
        }

        static int3 Period(float frequency, float3 extent) => math.max(1, (int3)math.round(frequency * extent));

        /// <summary>A z period too long to ever repeat within a loop, for Evolve values that can't wrap exactly.</summary>
        const int UnwrappedPeriod = 1 << 16;

        /// <summary>
        /// 2D only. Moves one octave through the hidden z axis by Evolve × time, so the noise changes in place.
        /// Each Evolve is 2 cells of the base octave (a 1-cell z period would freeze Value noise), and finer octaves
        /// travel further in proportion to their frequency, as if sliding through a real volume. When the octave's
        /// travel over the loop is a whole number of cells, the z period is set to it so the last frame wraps back
        /// to the first; otherwise the period is too long to repeat and Loop Crossfade hides the jump.
        /// </summary>
        static void Evolve(in NoiseLayer layer, float3 extent, float time, int baseX, ref int3 period, ref float3 p)
        {
            if (layer.evolve == 0f || extent.z != 0f) return;
            float cells = layer.evolve * 2f * period.x / baseX;
            float whole = math.round(cells);
            period.z = math.abs(cells - whole) < 1e-3f && math.abs(whole) >= 1f ? (int)math.abs(whole) : UnwrappedPeriod;
            p.z = 0.5f + cells * time;
        }

        static uint Seed(int seed, int octave) => Lowbias((uint)seed * 0x9E3779B9u + (uint)octave * 0x85EBCA6Bu);

        static uint Lowbias(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        static uint Hash(int3 c, int3 period, uint seed)
        {
            c = (c % period + period) % period;
            return Lowbias((uint)c.x ^ Lowbias((uint)c.y ^ Lowbias((uint)c.z ^ seed)));
        }

        static float3 Fade(float3 t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float Value(float3 p, int3 period, uint seed)
        {
            int3 i = (int3)math.floor(p);
            float3 u = Fade(p - i);
            const float inv = 1f / 16777215f;
            float c000 = (Hash(i, period, seed) & 0xFFFFFF) * inv;
            float c100 = (Hash(i + new int3(1, 0, 0), period, seed) & 0xFFFFFF) * inv;
            float c010 = (Hash(i + new int3(0, 1, 0), period, seed) & 0xFFFFFF) * inv;
            float c110 = (Hash(i + new int3(1, 1, 0), period, seed) & 0xFFFFFF) * inv;
            float c001 = (Hash(i + new int3(0, 0, 1), period, seed) & 0xFFFFFF) * inv;
            float c101 = (Hash(i + new int3(1, 0, 1), period, seed) & 0xFFFFFF) * inv;
            float c011 = (Hash(i + new int3(0, 1, 1), period, seed) & 0xFFFFFF) * inv;
            float c111 = (Hash(i + new int3(1, 1, 1), period, seed) & 0xFFFFFF) * inv;
            return math.lerp(
                math.lerp(math.lerp(c000, c100, u.x), math.lerp(c010, c110, u.x), u.y),
                math.lerp(math.lerp(c001, c101, u.x), math.lerp(c011, c111, u.x), u.y), u.z);
        }

        static float Grad(uint hash, float3 d)
        {
            // Ken Perlin's 12 cube-edge gradients (16 entries, 4 repeated).
            uint h = hash & 15u;
            float u = h < 8u ? d.x : d.y;
            float v = h < 4u ? d.y : (h == 12u || h == 14u ? d.x : d.z);
            return ((h & 1u) == 0u ? u : -u) + ((h & 2u) == 0u ? v : -v);
        }

        static float Perlin(float3 p, int3 period, uint seed)
        {
            int3 i = (int3)math.floor(p);
            float3 f = p - i;
            float3 u = Fade(f);
            float n000 = Grad(Hash(i, period, seed), f);
            float n100 = Grad(Hash(i + new int3(1, 0, 0), period, seed), f - new float3(1, 0, 0));
            float n010 = Grad(Hash(i + new int3(0, 1, 0), period, seed), f - new float3(0, 1, 0));
            float n110 = Grad(Hash(i + new int3(1, 1, 0), period, seed), f - new float3(1, 1, 0));
            float n001 = Grad(Hash(i + new int3(0, 0, 1), period, seed), f - new float3(0, 0, 1));
            float n101 = Grad(Hash(i + new int3(1, 0, 1), period, seed), f - new float3(1, 0, 1));
            float n011 = Grad(Hash(i + new int3(0, 1, 1), period, seed), f - new float3(0, 1, 1));
            float n111 = Grad(Hash(i + new int3(1, 1, 1), period, seed), f - new float3(1, 1, 1));
            float n = math.lerp(
                math.lerp(math.lerp(n000, n100, u.x), math.lerp(n010, n110, u.x), u.y),
                math.lerp(math.lerp(n001, n101, u.x), math.lerp(n011, n111, u.x), u.y), u.z);
            return math.saturate(n * 0.5f + 0.5f);
        }

        /// <summary>
        /// OpenSimplex-style noise on a body-centred cubic lattice: two cubic lattices, the second offset by half a cell,
        /// each point adding a gradient under a round (0.75 - d²)⁴ falloff. Both lattices line up with the axes, so it
        /// tiles with the same integer periods as Perlin while showing far less of a square grid.
        /// </summary>
        static float Simplex(float3 p, int3 period, uint seed)
        {
            float n = SimplexLattice(p, period, seed) + SimplexLattice(p - 0.5f, period, seed ^ 0xA511E9B3u);
            // The sum peaks near ±0.11, so 9 stretches it to fill -1 to 1.
            return math.saturate(n * 4.5f + 0.5f);
        }

        /// <summary>
        /// 2D simplex-style noise on a triangular lattice: columns 1 cell apart, odd rows shifted half a column, and an
        /// even number of rows per period spaced as close to equilateral (0.866) as the period allows, so it tiles in X and Y.
        /// A 3D slice would sit square on the 3D lattice and show its grid. Evolve can't move through z here, so it turns
        /// every gradient instead (flow noise): p.z - 0.5 is the evolve travel, and each Evolve of 2 cells is one full
        /// turn, so whole values loop. Each point turns one way or the other, for a swirling rather than rotating look.
        /// </summary>
        static float Simplex2D(float3 p, int3 period, uint seed)
        {
            int rows = math.max(2, 2 * (int)math.round(period.y / (2f * 0.8660254f)));
            float h = (float)period.y / rows;
            float turns = (p.z - 0.5f) * 0.5f;
            const float reach = 0.8660254f; // sqrt(0.75), the kernel's radius
            float n = 0f;
            int jEnd = (int)math.floor((p.y + reach) / h);
            for (int j = (int)math.floor((p.y - reach) / h); j <= jEnd; j++)
            {
                float off = (j & 1) * 0.5f;
                int iEnd = (int)math.floor(p.x - off + reach);
                for (int i = (int)math.floor(p.x - off - reach); i <= iEnd; i++)
                {
                    float2 d = p.xy - new float2(i + off, j * h);
                    float r = 0.75f - math.dot(d, d);
                    if (r <= 0f) continue;
                    uint hash = Hash(new int3(i, j, 0), new int3(period.x, rows, 1), seed);
                    float spin = (hash & 0x10000u) != 0u ? 1f : -1f;
                    float angle = ((hash & 0xFFFFu) / 65536f + spin * turns) * 2f * math.PI;
                    math.sincos(angle, out float s, out float c);
                    r *= r;
                    n += r * r * (c * d.x + s * d.y);
                }
            }
            // The sum peaks near ±0.0625 at equilateral spacing, so 16 stretches it to -1 to 1. Tighter rows (only
            // at frequency 1) pack more points in, so they're scaled down by the square root of the extra density.
            return math.saturate(n * 8f * math.sqrt(h / 0.8660254f) + 0.5f);
        }

        /// <summary>One cubic lattice's share of <see cref="Simplex"/>: only the 8 corners of p's cell are near enough to reach it.</summary>
        static float SimplexLattice(float3 p, int3 period, uint seed)
        {
            int3 i = (int3)math.floor(p);
            float n = 0f;
            for (int z = 0; z <= 1; z++)
            for (int y = 0; y <= 1; y++)
            for (int x = 0; x <= 1; x++)
            {
                int3 c = i + new int3(x, y, z);
                float3 d = p - c;
                float r = 0.75f - math.dot(d, d);
                if (r <= 0f) continue;
                r *= r;
                n += r * r * Grad(Hash(c, period, seed), d);
            }
            return n;
        }

        static float Worley(float3 p, int3 period, uint seed, float jitter, WorleyMode mode)
        {
            int3 cell = (int3)math.floor(p);
            float f1 = 9f, f2 = 9f;
            uint nearest = 0u;
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                int3 c = cell + new int3(x, y, z);
                uint h = Hash(c, period, seed);
                float3 r = new float3(h & 0x3FFu, (h >> 10) & 0x3FFu, (h >> 20) & 0x3FFu) / 1023f;
                float3 point = (float3)c + 0.5f + (r - 0.5f) * jitter;
                float d = math.distancesq(p, point);
                if (d < f1) { f2 = f1; f1 = d; nearest = h; }
                else if (d < f2) { f2 = d; }
            }
            // Fresh bits for the shade, so it doesn't follow the point's jitter.
            if (mode == WorleyMode.CellID) return (Lowbias(nearest ^ 0x5BD1E995u) & 0xFFFFFFu) / 16777215f;
            f1 = math.sqrt(f1);
            f2 = math.sqrt(f2);
            return math.saturate(mode switch
            {
                WorleyMode.F2 => f2 * 0.75f,
                WorleyMode.F2MinusF1 => f2 - f1,
                _ => f1,
            });
        }
    }
}
