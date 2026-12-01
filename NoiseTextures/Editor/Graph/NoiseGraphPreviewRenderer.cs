using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>What a preview shows: the image, one of its channels, or the normal or flow map Bake would write from it.</summary>
    internal enum NoisePreviewView { RGB, R, G, B, A, Normal, Flow }

    /// <summary>
    /// Renders one cell of a noise graph (a frame, variation or slice) into a preview texture, for whichever of the
    /// graph's Preview nodes and Outputs is picked, and optionally a small view of every one of them. Node results
    /// are cached between renders, so an edit only reworks what it affects. Shared by the panel inside the graph
    /// window and the standalone preview window.
    /// </summary>
    internal sealed class NoiseGraphPreviewRenderer : IDisposable
    {
        /// <summary>The last render of the picked target, or null before the first one.</summary>
        public Texture2D Texture { get; private set; }
        /// <summary>One line about the last render: what's shown, its size and how long it took.</summary>
        public string Status { get; private set; } = "";
        public readonly List<string> Problems = new List<string>();
        /// <summary>How many cells the picked target has: frames, variations or slices. 1 for a single texture.</summary>
        public int Depth { get; private set; } = 1;
        /// <summary>True when the cells are frames of an animation, which can be played.</summary>
        public bool IsFlipbook { get; private set; }
        /// <summary>What one cell is called: Frame, Slice or Cell.</summary>
        public string CellName { get; private set; } = "Cell";
        /// <summary>Everything the graph offers to preview, in the order <see cref="NoiseGraph.PreviewTargets"/> gives them.</summary>
        public readonly List<string> TargetLabels = new List<string>();
        /// <summary>Which of <see cref="TargetLabels"/> the last render showed.</summary>
        public int TargetIndex { get; private set; }
        /// <summary>The plain image of every target, in step with <see cref="TargetLabels"/>; empty unless asked for.</summary>
        public readonly List<Texture2D> Thumbnails = new List<Texture2D>();

        readonly NoiseGraphCache cache = new NoiseGraphCache();

        public void Dispose()
        {
            if (Texture) UnityEngine.Object.DestroyImmediate(Texture);
            Texture = null;
            SetThumbnailCount(0);
            cache.Dispose();
        }

        void SetThumbnailCount(int count)
        {
            for (int i = Thumbnails.Count - 1; i >= count; i--)
            {
                if (Thumbnails[i]) UnityEngine.Object.DestroyImmediate(Thumbnails[i]);
                Thumbnails.RemoveAt(i);
            }
            while (Thumbnails.Count < count) Thumbnails.Add(null);
        }

        static Texture2D Sized(Texture2D texture, int size)
        {
            if (texture && texture.width == size) return texture;
            if (texture) UnityEngine.Object.DestroyImmediate(texture);
            // sRGB, so raw values display the same as they will in a saved PNG.
            return new Texture2D(size, size, TextureFormat.RGBA32, false, false)
            {
                wrapMode = TextureWrapMode.Repeat,
                filterMode = size > 256 ? FilterMode.Bilinear : FilterMode.Point,
                hideFlags = HideFlags.HideAndDontSave,
            };
        }

        /// <summary>One cell's flow, packed 0-1 for display. A 3D slice is measured with its neighbours either side.</summary>
        NativeArray<float4> FlowPreview(NoiseGraphNode target, OutputNode output, NativeArray<float4> pixels, int slice, int size, bool rgba, string port)
        {
            int channel = rgba && output != null ? output.FlowChannelIndex : 0;
            bool reverse = output != null && output.ReverseFlow;
            NativeArray<float4> flow;
            if (output == null || !output.Is3D)
            {
                flow = NoiseTextureGenerator.GenerateFlow(pixels, size, 1, 1, 1, false, rgba, channel, reverse, Allocator.TempJob);
            }
            else
            {
                // Slices slice-1, slice, slice+1 side by side as a 3-deep volume; the middle one has its real neighbours.
                int depth = output.Depth;
                using var window = new NativeArray<float4>(size * size * 3, Allocator.TempJob);
                for (int k = 0; k < 3; k++)
                {
                    NativeArray<float4> source = k == 1 ? pixels
                        : NoiseGraphEvaluator.RenderCell(target, output, (slice + k - 1 + depth) % depth, Allocator.TempJob, null, out _, cache, port);
                    for (int y = 0; y < size; y++)
                        NativeArray<float4>.Copy(source, y * size, window, y * size * 3 + k * size, size);
                    if (k != 1) source.Dispose();
                }
                using NativeArray<float4> wide = NoiseTextureGenerator.GenerateFlow(window, size, 3, 1, 3, true, rgba, channel, reverse, Allocator.TempJob);
                flow = new NativeArray<float4>(size * size, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                for (int y = 0; y < size; y++)
                    NativeArray<float4>.Copy(wide, y * size * 3 + size, flow, y * size, size);
            }
            NoiseTextureGenerator.PackFlow(flow, output != null && output.Is3D);
            return flow;
        }

        static bool IsRgba(NoiseGraphNode target)
            => target is OutputNode output ? !output.Grayscale : target is PreviewNode preview && !preview.Grayscale;

        /// <summary>
        /// Renders cell <paramref name="slice"/> of the target at <paramref name="targetIndex"/> (clamped to what the
        /// graph has). With <paramref name="thumbnails"/>, also the plain image of every target.
        /// </summary>
        public void Render(NoiseGraph graph, int slice = 0, NoisePreviewView view = NoisePreviewView.RGB, float clip = 0f,
            int targetIndex = 0, bool thumbnails = false)
        {
            Problems.Clear();
            TargetLabels.Clear();
            Status = "";
            if (graph == null) return;

            List<NoisePreviewTarget> targets = graph.PreviewTargets();
            graph.Validate(Problems);
            foreach (NoisePreviewTarget each in targets) TargetLabels.Add(each.Label);
            if (targets.Count == 0)
            {
                Depth = 1;
                IsFlipbook = false;
                TargetIndex = 0;
                SetThumbnailCount(0);
                return;
            }

            TargetIndex = Mathf.Clamp(targetIndex, 0, targets.Count - 1);
            NoiseGraphNode target = targets[TargetIndex].Node;
            OutputNode output = targets[TargetIndex].Output;
            Depth = output != null ? output.Depth : 1;
            IsFlipbook = output != null && output.IsFlipbook;
            CellName = output != null ? output.CellName : "Cell";
            int size = output != null ? output.Size : 256;
            Texture = Sized(Texture, size);

            cache.Begin();
            var watch = Stopwatch.StartNew();
            try
            {
                using NativeArray<float4> pixels = NoiseGraphEvaluator.RenderCell(target, output, slice, Allocator.TempJob, Problems, out int nodeCount, cache);
                NativeArray<Color32> destination = Texture.GetPixelData<Color32>(0);
                bool rgba = IsRgba(target);
                // An Output's Normal In and Flowmap In, when wired, are what its maps are made from.
                string mapSource = target is OutputNode shownOutput
                    ? view == NoisePreviewView.Normal ? shownOutput.NormalSource : view == NoisePreviewView.Flow ? shownOutput.FlowSource : null
                    : null;
                if (view == NoisePreviewView.Normal && (output == null || output.CanBakeNormalMap))
                {
                    // What Bake writes for this cell with Bake Normal Map on (each cell wraps on itself there too).
                    using NativeArray<float4> heights = mapSource != null
                        ? NoiseGraphEvaluator.RenderCell(target, output, slice, Allocator.TempJob, Problems, out _, cache, mapSource)
                        : new NativeArray<float4>(pixels, Allocator.TempJob);
                    using NativeArray<float4> normals = NoiseTextureGenerator.GenerateNormals(heights, size, 1, 1,
                        rgba && mapSource == null && output != null ? output.HeightChannelIndex : 0, output != null ? output.NormalHeight : 0.04f,
                        output != null && output.NormalDirectX, Allocator.TempJob);
                    NoiseTextureGenerator.ToPreview(normals, destination, -1);
                }
                else if (view == NoisePreviewView.Flow)
                {
                    // What Bake writes with Bake Flow Map on, packed as in a PNG (0.5 grey is still), except that it's
                    // scaled to this cell's strongest flow where the bake uses the strongest in the whole texture.
                    using NativeArray<float4> heights = mapSource != null
                        ? NoiseGraphEvaluator.RenderCell(target, output, slice, Allocator.TempJob, Problems, out _, cache, mapSource)
                        : new NativeArray<float4>(pixels, Allocator.TempJob);
                    using NativeArray<float4> flow = FlowPreview(target, output, heights, slice, size, rgba && mapSource == null, mapSource);
                    NoiseTextureGenerator.ToPreview(flow, destination, -1);
                }
                else
                {
                    int channel = rgba && view >= NoisePreviewView.R && view <= NoisePreviewView.A ? (int)view - (int)NoisePreviewView.R : -1;
                    NoiseTextureGenerator.ToPreview(pixels, destination, channel, clip, Encode(target, output, channel));
                }
                Texture.Apply(false);
                watch.Stop();
                Status = $"{targets[TargetIndex].Label}  ·  {size} × {size}  ·  {nodeCount} nodes reworked  ·  {watch.Elapsed.TotalMilliseconds:0.0} ms";

                if (thumbnails && targets.Count > 1)
                {
                    SetThumbnailCount(targets.Count);
                    for (int i = 0; i < targets.Count; i++) RenderThumbnail(i, targets[i], slice);
                }
                else SetThumbnailCount(0);
            }
            catch (Exception exception)
            {
                Problems.Add(exception.Message);
                UnityEngine.Debug.LogException(exception);
            }
            finally
            {
                cache.Trim();
            }
        }

        /// <summary>
        /// Show what a shader samples: linear noise (and alpha, which is never decoded) looks brighter on screen in a
        /// Linear project; sRGB noise shows as stored.
        /// </summary>
        static bool Encode(NoiseGraphNode target, OutputNode output, int channel)
        {
            bool srgb = output != null && target == output && output.SRGB;
            return PlayerSettings.colorSpace == ColorSpace.Linear && (!srgb || channel == 3);
        }

        void RenderThumbnail(int index, NoisePreviewTarget target, int slice)
        {
            int size = target.Output != null ? target.Output.Size : 256;
            Thumbnails[index] = Sized(Thumbnails[index], size);
            using NativeArray<float4> pixels = NoiseGraphEvaluator.RenderCell(target.Node, target.Output, slice, Allocator.TempJob, null, out _, cache);
            NoiseTextureGenerator.ToPreview(pixels, Thumbnails[index].GetPixelData<Color32>(0), -1, 0f, Encode(target.Node, target.Output, -1));
            Thumbnails[index].Apply(false);
        }
    }
}
