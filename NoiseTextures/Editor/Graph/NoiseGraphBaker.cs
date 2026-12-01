using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// Bakes a noise graph's Output to a PNG or EXR next to the graph, named after it (Lava.noisegraph → Lava.png,
    /// overwriting any earlier bake), and sets up its importer to match. With the
    /// Output's Bake Normal Map and Bake Flow Map on, those are saved alongside it (Lava_NormalOGL.png, Lava_Flow.png).
    /// </summary>
    internal static class NoiseGraphBaker
    {
        const string MenuPath = "Assets/Bake Noise Graph";

        /// <summary>
        /// Where an Output's texture is baked: next to the graph, named after it (plus the Output's Suffix), in the
        /// Output's file type.
        /// </summary>
        public static string OutputPath(string graphPath, OutputNode output) => SiblingPath(graphPath, output, "", Extension(output));

        static string Extension(OutputNode output) => output.FileType == OutputFormat.EXR ? ".exr" : ".png";

        static string SiblingPath(string graphPath, OutputNode output, string suffix, string extension)
            => Path.Combine(Path.GetDirectoryName(graphPath) ?? "", output.BakeName(Path.GetFileNameWithoutExtension(graphPath)) + suffix + extension).Replace('\\', '/');

        /// <summary>Every file baking an Output writes: its texture, then its normal and flow maps if those are switched on.</summary>
        public static List<string> Files(string graphPath, OutputNode output)
        {
            var files = new List<string> { OutputPath(graphPath, output) };
            if (output.BakeNormalMap) files.Add(SiblingPath(graphPath, output, output.NormalDirectX ? "_NormalDX" : "_NormalOGL", ".png"));
            if (output.BakeFlowMap) files.Add(SiblingPath(graphPath, output, "_Flow", Extension(output)));
            return files;
        }

        [MenuItem(MenuPath, true)]
        static bool CanBakeSelected() => IsGraphPath(SelectedPath());

        [MenuItem(MenuPath, false, 2000)]
        static void BakeSelected()
        {
            string path = SelectedPath();
            Bake(GraphDatabase.LoadGraph<NoiseGraph>(path), path);
        }

        static string SelectedPath() => Selection.activeObject ? AssetDatabase.GetAssetPath(Selection.activeObject) : null;

        internal static bool IsGraphPath(string path)
            => !string.IsNullOrEmpty(path) && path.EndsWith("." + NoiseGraph.AssetExtension, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Every cell of the Output's texture as one atlas (a single texture is one cell), before any sRGB conversion.
        /// Cells are laid out as Unity's importer expects: cell 0 top-left, left to right, then top to bottom, while a
        /// texture's rows start at the bottom. The caller disposes the result.
        /// </summary>
        /// <param name="port">One of the Output's inputs to render instead of its image, as grayscale (Normal In, say).</param>
        internal static NativeArray<float4> RenderAtlas(OutputNode output, List<string> problems, bool showProgress, string port = null)
        {
            int size = output.Size, columns = output.Columns, rows = output.Rows, depth = output.Depth;
            int width = output.AtlasWidth;
            var pixels = new NativeArray<float4>(width * output.AtlasHeight, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                for (int cell = 0; cell < depth; cell++)
                {
                    if (showProgress && depth > 1)
                        EditorUtility.DisplayProgressBar("Noise Graph", $"Baking {output.CellName.ToLowerInvariant()} {cell + 1} of {depth}…", (float)cell / depth);
                    // Every cell has the same problems, so the first one's are enough.
                    NativeArray<float4> image = NoiseGraphEvaluator.RenderCell(output, output, cell, Allocator.TempJob, cell == 0 ? problems : null, out _, null, port);
                    int origin = (rows - 1 - cell / columns) * size * width + cell % columns * size;
                    for (int y = 0; y < size; y++)
                        NativeArray<float4>.Copy(image, y * size, pixels, origin + y * width, size);
                    image.Dispose();
                }
                return pixels;
            }
            catch
            {
                pixels.Dispose();
                throw;
            }
            finally
            {
                if (showProgress) EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>
        /// Bakes every Output of the graph as it is now (saved or not). Returns the first Output's texture path, or
        /// null when the graph can't be baked.
        /// </summary>
        public static string Bake(NoiseGraph graph, string graphPath)
        {
            if (graph == null || !IsGraphPath(graphPath))
            {
                Debug.LogError("Save the noise graph as an asset before baking.");
                return null;
            }
            List<OutputNode> outputs = graph.Outputs();
            if (outputs.Count == 0)
            {
                Debug.LogError("The noise graph has no Output node, so there's nothing to bake.");
                return null;
            }
            var errors = new List<string>();
            graph.Errors(errors);
            if (errors.Count > 0)
            {
                foreach (string error in errors) Debug.LogError(error);
                return null;
            }

            string first = null;
            foreach (OutputNode output in outputs)
            {
                string path = BakeOutput(output, graphPath);
                first ??= path;
            }
            return first;
        }

        /// <summary>Bakes one Output's texture, and its normal and flow maps if those are switched on.</summary>
        static string BakeOutput(OutputNode output, string graphPath)
        {
            string path = OutputPath(graphPath, output);
            string normalPath = output.BakeNormalMap ? SiblingPath(graphPath, output, output.NormalDirectX ? "_NormalDX" : "_NormalOGL", ".png") : null;
            string flowPath = output.BakeFlowMap ? SiblingPath(graphPath, output, "_Flow", Extension(output)) : null;

            uint width = (uint)output.AtlasWidth, height = (uint)output.AtlasHeight;
            bool gray = output.Grayscale;
            bool exr = output.FileType == OutputFormat.EXR;
            // Only 8-bit RGBA has an sRGB format to import as; anything else is converted to linear before saving,
            // which shaders read the same way.
            bool hardwareSrgb = output.SRGB && !gray && !exr && !output.Png16Bit;

            var problems = new List<string>();
            NativeArray<float4> pixels = RenderAtlas(output, problems, true);
            try
            {
                foreach (string problem in problems) Debug.LogWarning(problem);

                // The maps are measured from the image as authored, so they come before the sRGB conversion.
                if (normalPath != null)
                {
                    // From Normal In when it's wired, else from the image itself.
                    string source = output.NormalSource;
                    NativeArray<float4> heights = source != null ? RenderAtlas(output, null, true, source) : pixels;
                    using NativeArray<float4> normals = NoiseTextureGenerator.GenerateNormals(heights, output.Size, output.Columns, output.Rows,
                        source != null ? 0 : output.HeightChannelIndex, output.NormalHeight, output.NormalDirectX, Allocator.TempJob);
                    if (source != null) heights.Dispose();
                    File.WriteAllBytes(Path.GetFullPath(normalPath), NoiseTextureGenerator.EncodePng(normals, width, height, 3, output.NormalMap16Bit));
                }
                if (flowPath != null)
                {
                    // From Flowmap In when it's wired (one image, so a volume reads it at three offsets), else from the image itself.
                    string source = output.FlowSource;
                    NativeArray<float4> heights = source != null ? RenderAtlas(output, null, true, source) : pixels;
                    using NativeArray<float4> flow = NoiseTextureGenerator.GenerateFlow(heights, output.Size, output.Columns, output.Rows, output.Depth,
                        output.Is3D, source == null && !gray, source != null ? 0 : output.FlowChannelIndex, output.ReverseFlow, Allocator.TempJob);
                    if (source != null) heights.Dispose();
                    // A PNG can't hold negatives, so it packs -1..1 into 0..1; an EXR stores the signed values as they are.
                    if (!exr) NoiseTextureGenerator.PackFlow(flow, output.Is3D);
                    byte[] encodedFlow = exr
                        ? NoiseTextureGenerator.EncodeExr(flow, width, height, 4, output.ExrHalf)
                        : NoiseTextureGenerator.EncodePng(flow, width, height, 3, output.Png16Bit);
                    File.WriteAllBytes(Path.GetFullPath(flowPath), encodedFlow);
                }

                if (output.SRGB && !hardwareSrgb)
                    new NoiseTextureGenerator.SrgbToLinearJob { pixels = pixels }.Schedule(pixels.Length, 4096).Complete();
                int channels = gray ? 1 : 4;
                byte[] encoded = exr
                    ? NoiseTextureGenerator.EncodeExr(pixels, width, height, channels, output.ExrHalf)
                    : NoiseTextureGenerator.EncodePng(pixels, width, height, channels, output.Png16Bit);
                File.WriteAllBytes(Path.GetFullPath(path), encoded);
            }
            finally
            {
                pixels.Dispose();
            }

            ImportTexture(output, path, hardwareSrgb);
            Debug.Log($"Noise Graph Baked: {path}", AssetDatabase.LoadAssetAtPath<Texture>(path));
            if (normalPath != null)
            {
                ImportNormalMap(output, normalPath);
                Debug.Log($"Normal Map Baked: {normalPath}", AssetDatabase.LoadAssetAtPath<Texture>(normalPath));
            }
            if (flowPath != null)
            {
                ImportFlowMap(output, flowPath);
                Debug.Log($"Flow Map Baked: {flowPath}", AssetDatabase.LoadAssetAtPath<Texture>(flowPath));
            }
            return path;
        }

        /// <summary>The settings every baked file shares: its shape, its grid of cells, tiling and mipmaps.</summary>
        static TextureImporter BeginImport(OutputNode output, string path, TextureImporterType type, bool is3D, Action<TextureImporterSettings> configure)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = type;
            var settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = is3D ? TextureImporterShape.Texture3D : TextureImporterShape.Texture2D;
            settings.flipbookColumns = output.Columns;
            settings.flipbookRows = output.Rows;
            settings.wrapMode = TextureWrapMode.Repeat;
            settings.mipmapEnabled = output.GenerateMipmaps;
            configure?.Invoke(settings);
            importer.SetTextureSettings(settings);
            // An atlas is often wider than the default 2048 limit; letting it downscale would break the grid of cells.
            importer.maxTextureSize = Mathf.Max(importer.maxTextureSize, Mathf.NextPowerOfTwo(Mathf.Max(output.AtlasWidth, output.AtlasHeight)));
            return importer;
        }

        /// <summary>Sets the compression and the default platform's format (Automatic when compressed, so each platform picks its own), then reimports.</summary>
        static void FinishImport(TextureImporter importer, bool compressed, TextureImporterFormat uncompressed)
        {
            importer.textureCompression = compressed ? TextureImporterCompression.CompressedHQ : TextureImporterCompression.Uncompressed;
            var platform = importer.GetDefaultPlatformTextureSettings();
            platform.format = compressed ? TextureImporterFormat.Automatic : uncompressed;
            importer.SetPlatformTextureSettings(platform);
            importer.SaveAndReimport();
        }

        static void ImportTexture(OutputNode output, string path, bool hardwareSrgb)
        {
            bool gray = output.Grayscale;
            TextureImporter importer = BeginImport(output, path, gray ? TextureImporterType.SingleChannel : TextureImporterType.Default, output.Is3D, settings =>
            {
                settings.sRGBTexture = hardwareSrgb;
                settings.alphaIsTransparency = false;
                if (gray) settings.singleChannelComponent = TextureImporterSingleChannelComponent.Red;
            });
            FinishImport(importer, output.Compressed, gray ? UncompressedGrayFormat(output) : UncompressedColorFormat(output));
        }

        static void ImportNormalMap(OutputNode output, string path)
        {
            TextureImporter importer = BeginImport(output, path, TextureImporterType.NormalMap, false, null);
            // Imported as written: a DirectX map keeps its green-down data rather than being flipped back on import.
            importer.flipGreenChannel = false;
            // Left Automatic, a 16-bit normal map imports as 8-bit, and Normal Map importers reject RGBA 64 bit; RGBA Half is accepted.
            FinishImport(importer, output.Compressed, output.NormalMap16Bit ? TextureImporterFormat.RGBAHalf : TextureImporterFormat.Automatic);
        }

        static void ImportFlowMap(OutputNode output, string path)
        {
            TextureImporter importer = BeginImport(output, path, TextureImporterType.Default, output.Is3D, settings =>
            {
                settings.sRGBTexture = false;
                settings.alphaIsTransparency = false;
            });
            // Compressed HDR (BC6H) is unsigned in Unity, so a signed EXR field would lose its negative half.
            bool compressed = output.Compressed && output.FileType != OutputFormat.EXR;
            FinishImport(importer, compressed, UncompressedColorFormat(output));
        }

        // The uncompressed formats that keep everything the file holds, as NoiseTextureGenerator picks them: left
        // Automatic, the importer reads 16-bit PNGs as 8-bit and float EXRs as half.

        static TextureImporterFormat UncompressedGrayFormat(OutputNode output)
        {
            if (output.FileType == OutputFormat.EXR) return output.ExrHalf ? TextureImporterFormat.R16 : TextureImporterFormat.RFloat;
            return output.Png16Bit ? TextureImporterFormat.R16 : TextureImporterFormat.Automatic;
        }

        static TextureImporterFormat UncompressedColorFormat(OutputNode output)
        {
            if (output.FileType == OutputFormat.EXR) return output.ExrHalf ? TextureImporterFormat.RGBAHalf : TextureImporterFormat.RGBAFloat;
            return output.Png16Bit ? TextureImporterFormat.RGBAHalf : TextureImporterFormat.Automatic;
        }
    }
}
