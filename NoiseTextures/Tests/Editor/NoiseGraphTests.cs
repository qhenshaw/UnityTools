using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityTools.NoiseTextures.Graphs;

namespace UnityTools.NoiseTextures.Tests
{
    /// <summary>
    /// Tests for the noise graph that run without the graph window: graphs are built from code in a scratch folder,
    /// evaluated, and baked where the test is about the files.
    /// </summary>
    public class NoiseGraphTests
    {
        const string Folder = "Assets/__NoiseGraphTests";
        const string Showcase = "Assets/Demo/Scenes/VFXShowcase/";

        [OneTimeSetUp]
        public void CreateFolder()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", "__NoiseGraphTests");
        }

        [OneTimeTearDown]
        public void DeleteFolder() => AssetDatabase.DeleteAsset(Folder);

        // ---- Building graphs ----

        static NoiseGraph NewGraph(string name) => NoiseGraphAuthoring.Create($"{Folder}/{name}.{NoiseGraph.AssetExtension}");

        static void Option<T>(NoiseGraphNode node, string name, T value)
            => Assert.IsTrue(NoiseGraphAuthoring.SetOption(node, name, value), $"Couldn't set {node.GetType().Name}'s {name} option to {value}.");

        static void Set<T>(NoiseGraphNode node, string name, T value)
            => Assert.IsTrue(NoiseGraphAuthoring.Set(node, name, value), $"Couldn't set {node.GetType().Name}.{name} to {value}.");

        static void Wire(NoiseGraph graph, NoiseGraphNode from, NoiseGraphNode to, string toPort, string fromPort = NoiseGraphNode.OutPort)
            => Assert.IsTrue(NoiseGraphAuthoring.Wire(graph, from, to, toPort, fromPort), $"Couldn't wire {from.GetType().Name}.{fromPort} into {to.GetType().Name}.{toPort}.");

        /// <summary>A graph of one Noise node wired into an Output.</summary>
        static (NoiseGraph graph, NoiseNode noise, OutputNode output) NoiseIntoOutput(string name, TextureSize size = TextureSize._32)
        {
            NoiseGraph graph = NewGraph(name);
            var noise = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", size);
            Wire(graph, noise, output, NoiseGraphNode.InPort);
            return (graph, noise, output);
        }

        static void MakeFlipbook(OutputNode output, int columns, int rows)
        {
            Option(output, "Layout", TextureLayout.Flipbook);
            Set(output, "Columns", columns);
            Set(output, "Rows", rows);
        }

        // ---- Evaluating ----

        /// <summary>The Output's image in a given context, copied so it outlives the evaluator.</summary>
        static float4[] Pixels(NoiseGraphNode output, NoiseGraphContext context)
        {
            using var evaluator = new NoiseGraphEvaluator(context);
            return evaluator.Pixels(output).ToArray();
        }

        static float4[] Cell(OutputNode output, int cell)
        {
            using NativeArray<float4> pixels = NoiseGraphEvaluator.RenderCell(output, output, cell, Allocator.TempJob, null, out _);
            return pixels.ToArray();
        }

        static float LargestDifference(float4[] a, float4[] b)
        {
            Assert.AreEqual(a.Length, b.Length, "The images are different sizes.");
            float worst = 0f;
            for (int i = 0; i < a.Length; i++) worst = math.max(worst, math.cmax(math.abs(a[i] - b[i])));
            return worst;
        }

        // ---- 21. Scroll ----

        [Test]
        public void Scroll_ByWholeNumbers_EndsTheLoopWhereItBegan()
        {
            var (graph, noise, output) = NoiseIntoOutput("Scroll");
            MakeFlipbook(output, 4, 2);
            var scroll = NoiseGraphAuthoring.Add<ScrollNode>(graph);
            Set(scroll, "Amount", new Vector2(1f, -2f));
            Wire(graph, scroll, noise, NoiseGraphNode.CoordinatesPort);

            NoiseGraphContext start = NoiseGraphContext.For(output, 0);
            NoiseGraphContext middle = start, end = start;
            middle.Time = 0.3f;
            end.Time = 1f;

            float4[] first = Pixels(output, start);
            Assert.Less(LargestDifference(first, Pixels(output, end)), 1e-3f, "A whole-number scroll should end the loop on the first frame.");
            Assert.Greater(LargestDifference(first, Pixels(output, middle)), 0.05f, "The noise should have moved partway through the loop.");
        }

        [Test]
        public void Scroll_ByAFraction_DoesNotLoop()
        {
            var (graph, noise, output) = NoiseIntoOutput("ScrollFraction");
            MakeFlipbook(output, 4, 2);
            var scroll = NoiseGraphAuthoring.Add<ScrollNode>(graph);
            Set(scroll, "Amount", new Vector2(0.37f, 0f));
            Wire(graph, scroll, noise, NoiseGraphNode.CoordinatesPort);

            NoiseGraphContext start = NoiseGraphContext.For(output, 0), end = start;
            end.Time = 1f;
            Assert.Greater(LargestDifference(Pixels(output, start), Pixels(output, end)), 0.05f);
        }

        // ---- 22. Loop Crossfade ----

        [Test]
        public void LoopCrossfade_BlendsTheLastFramesTowardTheFirst()
        {
            var (_, noise, output) = NoiseIntoOutput("Crossfade");
            MakeFlipbook(output, 4, 2);
            // An Evolve that isn't a multiple of a half doesn't loop, which is the jump the crossfade hides.
            Set(noise, "Evolve", 0.3f);
            Set(output, "Loop Crossfade", 0.25f);

            const int last = 7;
            NoiseGraphContext here = NoiseGraphContext.For(output, last);
            NoiseGraphContext before = here;
            before.Time = here.Time - 1f;
            float4[] thisCycle = Pixels(output, here), previousCycle = Pixels(output, before);
            Assert.Greater(LargestDifference(thisCycle, previousCycle), 0.05f, "The test needs a loop that jumps.");

            // Frame 8 of 8 is at time 0.875, halfway through the last quarter.
            float weight = math.smoothstep(0.75f, 1f, here.Time);
            Assert.AreEqual(0.5f, weight, 1e-5f);
            var expected = new float4[thisCycle.Length];
            for (int i = 0; i < expected.Length; i++) expected[i] = math.lerp(thisCycle[i], previousCycle[i], weight);
            Assert.Less(LargestDifference(expected, Cell(output, last)), 1e-5f, "The last frame should be half this cycle, half the one before.");

            Assert.Less(LargestDifference(Pixels(output, NoiseGraphContext.For(output, 0)), Cell(output, 0)), 1e-6f, "Frames before the crossfade are untouched.");
        }

        [Test]
        public void LoopCrossfade_AtZero_LeavesEveryFrameAlone()
        {
            var (_, noise, output) = NoiseIntoOutput("NoCrossfade");
            MakeFlipbook(output, 4, 2);
            Set(noise, "Evolve", 0.3f);
            Assert.Less(LargestDifference(Pixels(output, NoiseGraphContext.For(output, 7)), Cell(output, 7)), 1e-6f);
        }

        // ---- 23. Normal maps against the ones already baked in the project ----

        // SmokeFlipbook isn't here: its committed texture and normal map were baked from older settings, so they
        // match neither the graph nor the asset it was converted from.
        [TestCase("LavaFlow/Lava")]
        [TestCase("Splatter/Blob_SDF")]
        [TestCase("Splatter/Splatter_SDF")]
        public void NormalMap_MatchesTheOneBakedInTheProject(string name)
        {
            string graphPath = Showcase + name + "." + NoiseGraph.AssetExtension;
            string normalPath = Showcase + name + "_NormalOGL.png";
            if (!File.Exists(graphPath) || !File.Exists(normalPath)) Assert.Ignore($"{graphPath} or {normalPath} isn't in this project.");

            OutputNode output = GraphDatabase.LoadGraph<NoiseGraph>(graphPath).FindOutput();
            Assert.IsNotNull(output, "The graph has no Output node.");

            var baked = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                Assert.IsTrue(baked.LoadImage(File.ReadAllBytes(normalPath)), "Couldn't read the baked normal map.");
                Assert.AreEqual(output.AtlasWidth, baked.width, "The graph's atlas width differs from the baked normal map's.");
                Assert.AreEqual(output.AtlasHeight, baked.height, "The graph's atlas height differs from the baked normal map's.");
                Color32[] expected = baked.GetPixels32();

                using NativeArray<float4> atlas = NoiseGraphBaker.RenderAtlas(output, null, false);
                using NativeArray<float4> normals = NoiseTextureGenerator.GenerateNormals(atlas, output.Size, output.Columns, output.Rows,
                    output.HeightChannelIndex, output.NormalHeight, output.NormalDirectX, Allocator.TempJob);
                int worst = 0;
                long total = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    int3 actual = (int3)math.round(math.saturate(normals[i].xyz) * 255f);
                    int3 difference = math.abs(actual - new int3(expected[i].r, expected[i].g, expected[i].b));
                    worst = math.max(worst, math.cmax(difference));
                    total += math.csum(difference);
                }
                // Two steps of an 8-bit channel allows for rounding in the old bake.
                Assert.LessOrEqual(worst, 2, $"The graph's normal map differs from {normalPath} by up to {worst} of 255 " +
                                             $"(average {total / (double)(expected.Length * 3):0.###}). Either the graph or its Normal Strength, " +
                                             "Flip Height or Normal Format has changed since that file was baked, or the file is out of date.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(baked);
            }
        }

        // ---- 24. Flow maps ----

        [TestCase(false, OutputFormat.PNG)]
        [TestCase(false, OutputFormat.EXR)]
        [TestCase(true, OutputFormat.PNG)]
        [TestCase(true, OutputFormat.EXR)]
        public void FlowMap_BakesNextToTheTexture(bool is3D, OutputFormat fileType)
        {
            string name = $"Flow{(is3D ? "3D" : "2D")}{fileType}";
            var (graph, _, output) = NoiseIntoOutput(name);
            if (is3D)
            {
                Option(output, "Dimension", NoiseDimension.ThreeD);
                Set(output, "Columns", 8);
                Set(output, "Rows", 4);
            }
            Option(output, "File Type", fileType);
            Option(output, "Bake Flow Map", true);

            string graphPath = $"{Folder}/{name}.{NoiseGraph.AssetExtension}";
            Assert.IsNotNull(NoiseGraphBaker.Bake(graph, graphPath));

            string flowPath = $"{Folder}/{name}_Flow{(fileType == OutputFormat.EXR ? ".exr" : ".png")}";
            Assert.IsTrue(File.Exists(flowPath), $"{flowPath} wasn't written.");
            var importer = (TextureImporter)AssetImporter.GetAtPath(flowPath);
            Assert.IsNotNull(importer);
            Assert.AreEqual(is3D ? TextureImporterShape.Texture3D : TextureImporterShape.Texture2D, importer.textureShape);
            Assert.IsFalse(importer.sRGBTexture, "Flow is data, not colour.");
            Assert.AreEqual(TextureWrapMode.Repeat, importer.wrapMode);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FlowMap_IsScaledSoItsStrongestFlowHasLengthOne(bool is3D)
        {
            var (_, _, output) = NoiseIntoOutput($"FlowLength{(is3D ? "3D" : "2D")}");
            if (is3D)
            {
                Option(output, "Dimension", NoiseDimension.ThreeD);
                Set(output, "Columns", 8);
                Set(output, "Rows", 4);
            }
            using NativeArray<float4> atlas = NoiseGraphBaker.RenderAtlas(output, null, false);
            using NativeArray<float4> flow = NoiseTextureGenerator.GenerateFlow(atlas, output.Size, output.Columns, output.Rows, output.Depth,
                is3D, false, 0, false, Allocator.TempJob);
            float longest = 0f, largestZ = 0f;
            for (int i = 0; i < flow.Length; i++)
            {
                longest = math.max(longest, math.length(flow[i].xyz));
                largestZ = math.max(largestZ, math.abs(flow[i].z));
            }
            Assert.AreEqual(1f, longest, 1e-4f);
            if (is3D) Assert.Greater(largestZ, 0.01f, "A volume's flow should move through its depth too.");
            else Assert.AreEqual(0f, largestZ, "2D flow has no Z.");
        }

        // ---- 25. Export formats ----

        [TestCase(ChannelMode.Grayscale, OutputFormat.PNG, false, false, TextureImporterType.SingleChannel, TextureImporterFormat.Automatic)]
        [TestCase(ChannelMode.Grayscale, OutputFormat.PNG, true, false, TextureImporterType.SingleChannel, TextureImporterFormat.R16)]
        [TestCase(ChannelMode.RGBA, OutputFormat.PNG, false, false, TextureImporterType.Default, TextureImporterFormat.Automatic)]
        [TestCase(ChannelMode.RGBA, OutputFormat.PNG, true, false, TextureImporterType.Default, TextureImporterFormat.RGBAHalf)]
        [TestCase(ChannelMode.Grayscale, OutputFormat.EXR, false, false, TextureImporterType.SingleChannel, TextureImporterFormat.RFloat)]
        [TestCase(ChannelMode.Grayscale, OutputFormat.EXR, false, true, TextureImporterType.SingleChannel, TextureImporterFormat.R16)]
        [TestCase(ChannelMode.RGBA, OutputFormat.EXR, false, false, TextureImporterType.Default, TextureImporterFormat.RGBAFloat)]
        [TestCase(ChannelMode.RGBA, OutputFormat.EXR, false, true, TextureImporterType.Default, TextureImporterFormat.RGBAHalf)]
        public void Bake_WritesTheChosenFormat(ChannelMode channels, OutputFormat fileType, bool sixteenBit, bool half,
            TextureImporterType expectedType, TextureImporterFormat expectedFormat)
        {
            string name = $"Format{channels}{fileType}{(sixteenBit ? "16" : "")}{(half ? "Half" : "")}";
            NoiseGraph graph = NewGraph(name);
            var noise = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._32);
            Option(output, "Channels", channels);
            Option(output, "File Type", fileType);
            if (fileType == OutputFormat.PNG) Set(output, "Bit Depth", sixteenBit ? PngBitDepth.Sixteen : PngBitDepth.Eight);
            else Set(output, "EXR Precision", half ? ExrPrecision.Half : ExrPrecision.Float);
            Wire(graph, noise, output, channels == ChannelMode.Grayscale ? NoiseGraphNode.InPort : "G");

            string path = NoiseGraphBaker.Bake(graph, $"{Folder}/{name}.{NoiseGraph.AssetExtension}");
            Assert.IsNotNull(path);
            StringAssert.EndsWith(fileType == OutputFormat.EXR ? ".exr" : ".png", path);
            Assert.IsTrue(File.Exists(path), $"{path} wasn't written.");

            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            Assert.AreEqual(expectedType, importer.textureType);
            Assert.AreEqual(expectedFormat, importer.GetDefaultPlatformTextureSettings().format);
            Assert.AreEqual(TextureImporterCompression.Uncompressed, importer.textureCompression);
            Assert.AreEqual(TextureWrapMode.Repeat, importer.wrapMode);
            Assert.IsFalse(importer.sRGBTexture);
        }

        [Test]
        public void Bake_EightBitPng_HoldsTheImageRounded()
        {
            var (graph, _, output) = NoiseIntoOutput("PngContents");
            string path = NoiseGraphBaker.Bake(graph, $"{Folder}/PngContents.{NoiseGraph.AssetExtension}");
            float4[] expected = Cell(output, 0);

            var baked = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                Assert.IsTrue(baked.LoadImage(File.ReadAllBytes(path)));
                Assert.AreEqual(32, baked.width);
                Color32[] actual = baked.GetPixels32();
                for (int i = 0; i < actual.Length; i++)
                    Assert.AreEqual((int)math.round(math.saturate(expected[i].x) * 255f), actual[i].r, $"Pixel {i} of the PNG.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(baked);
            }
        }

        [TestCase(ChannelMode.RGBA, false, true)]
        [TestCase(ChannelMode.RGBA, true, false)]
        [TestCase(ChannelMode.Grayscale, false, false)]
        public void Bake_Srgb_UsesTheImportFlagOnlyWhereAnSrgbFormatExists(ChannelMode channels, bool sixteenBit, bool expectFlag)
        {
            string name = $"Srgb{channels}{(sixteenBit ? "16" : "8")}";
            var (graph, _, output) = NoiseIntoOutput(name);
            Option(output, "Channels", channels);
            Option(output, "sRGB", true);
            Set(output, "Bit Depth", sixteenBit ? PngBitDepth.Sixteen : PngBitDepth.Eight);
            string path = NoiseGraphBaker.Bake(graph, $"{Folder}/{name}.{NoiseGraph.AssetExtension}");
            Assert.AreEqual(expectFlag, ((TextureImporter)AssetImporter.GetAtPath(path)).sRGBTexture);
        }

        // ---- 26. Output validation ----

        static List<string> Errors(OutputNode output)
        {
            var messages = new List<string>();
            output.LayoutErrors(messages);
            return messages;
        }

        static List<string> Warnings(OutputNode output)
        {
            var messages = new List<string>();
            output.LayoutWarnings(messages);
            return messages;
        }

        [Test]
        public void Validation_ASingleTexture_HasNothingToSay()
        {
            var (_, _, output) = NoiseIntoOutput("ValidSingle");
            Assert.IsEmpty(Errors(output));
            Assert.IsEmpty(Warnings(output));
            Assert.AreEqual("32 × 32 texture", output.Describe());
        }

        [Test]
        public void Validation_AnAtlasPastUnitysLimit_IsAnErrorAndBlocksBaking()
        {
            var (graph, _, output) = NoiseIntoOutput("TooLarge", TextureSize._2048);
            MakeFlipbook(output, 16, 4);
            Assert.AreEqual(1, Errors(output).Count);
            StringAssert.Contains("32768 × 8192", Errors(output)[0]);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("larger than Unity's"));
            Assert.IsNull(NoiseGraphBaker.Bake(graph, $"{Folder}/TooLarge.{NoiseGraph.AssetExtension}"));
        }

        [Test]
        public void Validation_AVolumeDeeperThanUnityAllows_IsAnError()
        {
            var (_, _, output) = NoiseIntoOutput("TooDeep", TextureSize._16);
            Option(output, "Dimension", NoiseDimension.ThreeD);
            Set(output, "Columns", 64);
            Set(output, "Rows", 64);
            Assert.IsTrue(Errors(output).Exists(message => message.Contains("4096 slices deep")));
        }

        [Test]
        public void Validation_OneCell_IsAWarning()
        {
            var (_, _, output) = NoiseIntoOutput("OneFrame");
            MakeFlipbook(output, 1, 1);
            Assert.IsEmpty(Errors(output));
            Assert.AreEqual(1, Warnings(output).Count);
            StringAssert.Contains("only one frame", Warnings(output)[0]);
        }

        [Test]
        public void FitCube_MakesAVolumeAsDeepAsItIsWide()
        {
            var (graph, _, output) = NoiseIntoOutput("FitCube", TextureSize._128);
            Option(output, "Dimension", NoiseDimension.ThreeD);
            Assert.AreEqual(64, output.Depth, "A new volume starts at 8 × 8.");
            Assert.IsTrue(output.CanFitCube);
            Assert.AreEqual(1, Warnings(output).Count);

            Assert.IsTrue(NoiseGraphActions.FitCube(graph));
            Assert.AreEqual(16, output.Columns);
            Assert.AreEqual(8, output.Rows);
            Assert.AreEqual(128, output.Depth);
            Assert.IsEmpty(Warnings(output));
            Assert.IsFalse(NoiseGraphActions.FitCube(graph), "A cube has nothing left to fit.");
        }

        // ---- 27. Randomize Seeds and Auto Remap ----

        [Test]
        public void RandomizeSeeds_ChangesSeedsOnTheNode_AndLeavesWiredOnesAlone()
        {
            NoiseGraph graph = NewGraph("Seeds");
            var free = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var wired = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            Set(free, "Seed", 123456);
            IVariable variable = graph.CreateVariable("Shared Seed", 5, VariableKind.Local);
            IVariableNode variableNode = graph.AddVariableNode(variable, Vector2.zero);
            Assert.IsTrue(graph.Connect(variableNode.GetOutputPort(0), wired.GetInputPortByName("Seed")));

            // Seeds are drawn from 0 to 99999, so the starting value can't come up again.
            Assert.AreEqual(1, NoiseGraphActions.RandomizeSeeds(graph));
            Assert.AreNotEqual(123456, free.Setting("Seed", -1));
            Assert.AreEqual(5, wired.Setting("Seed", -1));
        }

        [Test]
        public void AutoRemap_StretchesTheRemapBeforeTheOutputToFillBlackToWhite()
        {
            NoiseGraph graph = NewGraph("AutoRemap");
            var noise = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var dim = NoiseGraphAuthoring.Add<MathNode>(graph);
            var remap = NoiseGraphAuthoring.Add<RemapNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._64);
            Option(dim, "Operation", NoiseMathOperation.Multiply);
            Set(dim, "B Value", 0.25f);
            Wire(graph, noise, dim, "A");
            Wire(graph, dim, remap, NoiseGraphNode.InPort);
            Wire(graph, remap, output, NoiseGraphNode.InPort);

            float before = 0f;
            foreach (float4 pixel in Cell(output, 0)) before = math.max(before, pixel.x);
            Assert.Less(before, 0.3f, "The test needs an image that doesn't reach white.");

            Assert.AreEqual(1, NoiseGraphActions.AutoRemap(graph));
            float min = 1f, max = 0f;
            foreach (float4 pixel in Cell(output, 0))
            {
                min = math.min(min, pixel.x);
                max = math.max(max, pixel.x);
            }
            Assert.AreEqual(0f, min, 1e-4f);
            Assert.AreEqual(1f, max, 1e-4f);
        }

        [Test]
        public void AutoRemap_WithNoRemapBeforeTheOutput_DoesNothing()
        {
            var (graph, _, _) = NoiseIntoOutput("NoRemap");
            Assert.AreEqual(0, NoiseGraphActions.AutoRemap(graph));
        }

        // ---- 28. Tiling ----

        static IEnumerable<TestCaseData> NoiseKinds()
        {
            foreach (NoiseType type in Enum.GetValues(typeof(NoiseType)))
            foreach (FractalType fractal in Enum.GetValues(typeof(FractalType)))
                yield return new TestCaseData(type, fractal);
        }

        [TestCaseSource(nameof(NoiseKinds))]
        public void Noise_Tiles_In2D(NoiseType type, FractalType fractal)
        {
            NoiseLayer layer = NoiseLayer.Create(type, 4, 3, 11);
            layer.fractal = fractal;
            AssertTiles(layer, new float3(1f, 1f, 0f), false);
        }

        [TestCaseSource(nameof(NoiseKinds))]
        public void Noise_Tiles_In3D_IncludingAVolumeThatIsNotACube(NoiseType type, FractalType fractal)
        {
            NoiseLayer layer = NoiseLayer.Create(type, 4, 3, 11);
            layer.fractal = fractal;
            AssertTiles(layer, new float3(1f, 1f, 1f), true);
            AssertTiles(layer, new float3(1f, 1f, 0.5f), true);
        }

        [TestCase(WorleyMode.F1)]
        [TestCase(WorleyMode.F2)]
        [TestCase(WorleyMode.F2MinusF1)]
        [TestCase(WorleyMode.CellID)]
        public void Worley_Tiles_InEveryMode(WorleyMode mode)
        {
            NoiseLayer layer = NoiseLayer.Create(NoiseType.Worley, 5, 2, 3);
            layer.worleyMode = mode;
            AssertTiles(layer, new float3(1f, 1f, 0f), false);
            AssertTiles(layer, new float3(1f, 1f, 1f), true);
        }

        /// <summary>One whole texture along any axis lands on the same value, which is what makes opposite edges meet.</summary>
        static void AssertTiles(NoiseLayer layer, float3 extent, bool throughDepth)
        {
            var random = new Unity.Mathematics.Random(12345);
            for (int i = 0; i < 300; i++)
            {
                float3 point = random.NextFloat3();
                if (!throughDepth) point.z = 0.5f;
                float here = Noise.Sample(layer, point, extent, 0f);
                Assert.AreEqual(here, Noise.Sample(layer, point + new float3(1f, 0f, 0f), extent, 0f), 2e-3f, $"Across X at {point}.");
                Assert.AreEqual(here, Noise.Sample(layer, point + new float3(0f, 1f, 0f), extent, 0f), 2e-3f, $"Across Y at {point}.");
                if (throughDepth)
                    Assert.AreEqual(here, Noise.Sample(layer, point + new float3(0f, 0f, 1f), extent, 0f), 2e-3f, $"Through Z at {point}.");
            }
        }

        // ---- 29. What the graph window integration relies on inside Graph Toolkit ----

        static Assembly GraphToolkit => typeof(Unity.GraphToolkit.Editor.Graph).Assembly;

        [Test]
        public void GraphToolkit_StillHasTheWindowClassThePreviewPanelLooksFor()
        {
            Type window = GraphToolkit.GetType("Unity.GraphToolkit.Editor.GraphViewEditorWindow");
            Assert.IsNotNull(window, "Graph Toolkit no longer has a GraphViewEditorWindow class, so NoiseGraphPreviewPanels.IsGraphWindow " +
                                     "won't recognise the graph window and the preview panel and the Output node's buttons won't appear.");
            Assert.IsTrue(typeof(EditorWindow).IsAssignableFrom(window));
        }

        [TestCase("ge-node")]
        [TestCase("ge-node-title-part")]
        public void GraphToolkit_StillUsesTheStyleClassTheOutputNodesButtonsLookFor(string styleClass)
        {
            const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (Type type in GraphToolkit.GetTypes())
            {
                foreach (FieldInfo field in type.GetFields(statics))
                {
                    if (field.FieldType != typeof(string) || type.ContainsGenericParameters) continue;
                    try
                    {
                        object value = field.IsLiteral ? field.GetRawConstantValue() : field.GetValue(null);
                        if (value as string == styleClass) return;
                    }
                    catch (Exception)
                    {
                        // A type that can't initialise outside the graph window; its fields can't be read here.
                    }
                }
            }
            Assert.Fail($"Graph Toolkit no longer names a style class \"{styleClass}\", which NoiseGraphPreviewPanel uses to find the Output " +
                        "node in the graph window. Its Bake button and summary won't appear until that lookup is updated.");
        }

        [Test]
        public void GraphToolkit_StillLetsOptionsAndEnumsBeSetThroughItsInternals()
        {
            var (_, _, output) = NoiseIntoOutput("Internals");
            // An enum option exercises both internal properties NoiseGraphAuthoring uses.
            Assert.IsTrue(NoiseGraphAuthoring.SetOption(output, "Size", TextureSize._64),
                "NoiseGraphAuthoring couldn't set an enum option. Graph Toolkit's NodeOption.PortModel, PortModel.EmbeddedValue or Constant.ObjectValue has changed.");
            Assert.AreEqual(64, output.Size);
        }

        // ---- Hidden settings keep their values ----

        [Test]
        public void HiddenSettings_ComeBackWithTheValueTheyHad()
        {
            var (_, _, output) = NoiseIntoOutput("Hidden");
            Option(output, "Bake Normal Map", true);
            Set(output, "Normal Strength", 9f);
            Set(output, "Bit Depth", PngBitDepth.Sixteen);
            Option(output, "Layout", TextureLayout.Atlas);
            // Reading the values is what records them, as every preview refresh does.
            Assert.AreEqual(0.09f, output.NormalHeight, 1e-6f);
            Assert.IsTrue(output.Png16Bit);
            Assert.IsTrue(output.IsVariationAtlas);

            Option(output, "Dimension", NoiseDimension.ThreeD);
            Option(output, "File Type", OutputFormat.EXR);
            Assert.IsNull(output.GetInputPortByName("Normal Strength"), "Normal settings are hidden in 3D.");
            Assert.IsNull(output.GetInputPortByName("Bit Depth"), "Bit Depth is hidden for EXR.");
            Assert.IsFalse(output.Png16Bit, "A hidden setting reads as its default.");

            Option(output, "Dimension", NoiseDimension.TwoD);
            Option(output, "File Type", OutputFormat.PNG);
            Assert.IsTrue(output.IsVariationAtlas, "Layout should come back as Atlas.");
            Assert.IsTrue(output.BakeNormalMap, "Bake Normal Map should come back on.");
            Assert.AreEqual(0.09f, output.NormalHeight, 1e-6f, "Normal Strength should come back as 9.");
            Assert.IsTrue(output.Png16Bit, "Bit Depth should come back as 16-bit.");
        }

        // ---- New nodes ----

        [Test]
        public void Blend_Mask_LeavesTheBaseWhereItIsBlack()
        {
            NoiseGraph graph = NewGraph("BlendMask");
            var noise = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var white = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var black = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var blend = NoiseGraphAuthoring.Add<BlendNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._32);
            Option(blend, "Mode", NoiseBlendMode.Normal);
            Set(white, "Value", 1f);
            Set(black, "Value", 0f);
            Wire(graph, noise, blend, "Base");
            Wire(graph, white, blend, "Layer");
            Wire(graph, black, blend, "Mask");
            Wire(graph, blend, output, NoiseGraphNode.InPort);
            float4[] masked = Cell(output, 0);

            Set(black, "Value", 1f);
            float4[] unmasked = Cell(output, 0);
            foreach (float4 pixel in unmasked) Assert.AreEqual(1f, pixel.x, 1e-6f, "A white mask blends fully.");

            NoiseGraph plain = NewGraph("BlendMaskReference");
            var plainNoise = NoiseGraphAuthoring.Add<NoiseNode>(plain);
            var plainOutput = NoiseGraphAuthoring.Add<OutputNode>(plain);
            Option(plainOutput, "Size", TextureSize._32);
            Wire(plain, plainNoise, plainOutput, NoiseGraphNode.InPort);
            Assert.Less(LargestDifference(Cell(plainOutput, 0), masked), 1e-6f, "A black mask leaves the Base as it is.");
        }

        [TestCase(NoiseMathOperation.Add, 0.75f)]
        [TestCase(NoiseMathOperation.Subtract, 0.25f)]
        [TestCase(NoiseMathOperation.Multiply, 0.125f)]
        [TestCase(NoiseMathOperation.Divide, 2f)]
        [TestCase(NoiseMathOperation.Min, 0.25f)]
        [TestCase(NoiseMathOperation.Max, 0.5f)]
        [TestCase(NoiseMathOperation.Power, 0.84089642f)]
        [TestCase(NoiseMathOperation.Difference, 0.25f)]
        [TestCase(NoiseMathOperation.Average, 0.375f)]
        public void Math_AppliesItsOperationToEveryPixel(NoiseMathOperation operation, float expected)
        {
            NoiseGraph graph = NewGraph("Math" + operation);
            var half = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var mathNode = NoiseGraphAuthoring.Add<MathNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._16);
            Option(mathNode, "Operation", operation);
            Set(half, "Value", 0.5f);
            Set(mathNode, "B Value", 0.25f);
            Wire(graph, half, mathNode, "A");
            Wire(graph, mathNode, output, NoiseGraphNode.InPort);
            foreach (float4 pixel in Cell(output, 0)) Assert.AreEqual(expected, pixel.x, 1e-5f);
        }

        [Test]
        public void Blur_KeepsAnImageTileable_AndItsAverage()
        {
            NoiseGraph graph = NewGraph("Blur");
            var noise = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._64);
            Wire(graph, noise, output, NoiseGraphNode.InPort);
            float4[] sharp = Cell(output, 0);

            NoiseGraph blurred = NewGraph("Blurred");
            var blurredNoise = NoiseGraphAuthoring.Add<NoiseNode>(blurred);
            var blurNode = NoiseGraphAuthoring.Add<BlurNode>(blurred);
            var blurredOutput = NoiseGraphAuthoring.Add<OutputNode>(blurred);
            Option(blurredOutput, "Size", TextureSize._64);
            Set(blurNode, "Radius", 0.1f);
            Wire(blurred, blurredNoise, blurNode, NoiseGraphNode.InPort);
            Wire(blurred, blurNode, blurredOutput, NoiseGraphNode.InPort);
            float4[] soft = Cell(blurredOutput, 0);

            double sharpTotal = 0, softTotal = 0;
            float sharpSpread = 0f, softSpread = 0f;
            for (int i = 0; i < sharp.Length; i++)
            {
                sharpTotal += sharp[i].x;
                softTotal += soft[i].x;
            }
            float mean = (float)(sharpTotal / sharp.Length);
            Assert.AreEqual(mean, (float)(softTotal / soft.Length), 1e-4f, "A wrapping blur moves brightness around without adding or losing any.");
            for (int i = 0; i < sharp.Length; i++)
            {
                sharpSpread = math.max(sharpSpread, math.abs(sharp[i].x - mean));
                softSpread = math.max(softSpread, math.abs(soft[i].x - mean));
            }
            Assert.Less(softSpread, sharpSpread, "A blurred image is flatter.");

            // Opposite edges of a blurred tileable image still meet: the jump across the seam is no bigger than between neighbours inside.
            const int size = 64;
            float seam = 0f, inside = 0f;
            for (int y = 0; y < size; y++)
            {
                seam = math.max(seam, math.abs(soft[y * size].x - soft[y * size + size - 1].x));
                inside = math.max(inside, math.abs(soft[y * size + 31].x - soft[y * size + 32].x));
            }
            Assert.Less(seam, inside * 3f + 1e-3f);
        }

        [Test]
        public void NormalMapNode_OnAFlatImage_PointsStraightUp()
        {
            NoiseGraph graph = NewGraph("FlatNormals");
            var flat = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var normal = NoiseGraphAuthoring.Add<NormalMapNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._16);
            Option(output, "Channels", ChannelMode.RGBA);
            Wire(graph, flat, normal, NoiseGraphNode.InPort);
            Wire(graph, normal, output, "R", "X");
            Wire(graph, normal, output, "G", "Y");
            Wire(graph, normal, output, "B", "Z");
            foreach (float4 pixel in Cell(output, 0))
            {
                Assert.AreEqual(0.5f, pixel.x, 1e-5f);
                Assert.AreEqual(0.5f, pixel.y, 1e-5f);
                Assert.AreEqual(1f, pixel.z, 1e-5f);
            }
        }

        [Test]
        public void NumberMath_ScalesACurveOverTheLoop()
        {
            var (graph, _, output) = NoiseIntoOutput("NumberMath");
            MakeFlipbook(output, 4, 1);
            var time = NoiseGraphAuthoring.Add<CycleTimeNode>(graph);
            var scale = NoiseGraphAuthoring.Add<NumberMathNode>(graph);
            Option(scale, "Operation", NoiseMathOperation.Multiply);
            Set(scale, "B", 0.5f);
            Assert.IsTrue(graph.Connect(time.GetOutputPortByName(NoiseGraphNode.OutPort), scale.GetInputPortByName("A")));
            Assert.IsTrue(graph.Connect(scale.GetOutputPortByName(NoiseGraphNode.OutPort), output.GetInputPortByName("Brightness")));

            // Frame 3 of 4 is at time 0.5, so brightness is 0.5 × 0.5.
            float4[] plain = Pixels(output, NoiseGraphContext.For(output, 2)), dimmed = Cell(output, 2);
            for (int i = 0; i < plain.Length; i++) Assert.AreEqual(plain[i].x * 0.25f, dimmed[i].x, 1e-5f);
        }

        // ---- Multiple Outputs ----

        static int PngWidth(string path)
        {
            var texture = new Texture2D(2, 2);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(path)));
                return texture.width;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void TwoOutputs_BakeToTheirOwnFiles()
        {
            var (graph, noise, output) = NoiseIntoOutput("TwoOutputs");
            var mask = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(mask, "Size", TextureSize._16);
            Set(mask, "Suffix", "Mask");
            Wire(graph, noise, mask, NoiseGraphNode.InPort);

            var errors = new List<string>();
            graph.Errors(errors);
            Assert.IsEmpty(errors);

            string path = NoiseGraphBaker.Bake(graph, $"{Folder}/TwoOutputs.{NoiseGraph.AssetExtension}");
            Assert.AreEqual($"{Folder}/TwoOutputs.png", path);
            Assert.AreEqual(32, PngWidth(path));
            Assert.AreEqual(16, PngWidth($"{Folder}/TwoOutputs_Mask.png"), "The second Output bakes at its own size, under its Suffix.");
            Assert.AreEqual(output, graph.FindOutput());
        }

        [Test]
        public void TwoOutputs_WithTheSameSuffix_CannotBeBaked()
        {
            var (graph, noise, _) = NoiseIntoOutput("ClashingOutputs");
            var second = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Wire(graph, noise, second, NoiseGraphNode.InPort);

            var errors = new List<string>();
            graph.Errors(errors);
            Assert.AreEqual(1, errors.Count);
            StringAssert.Contains("same file", errors[0]);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("same file"));
            Assert.IsNull(NoiseGraphBaker.Bake(graph, $"{Folder}/ClashingOutputs.{NoiseGraph.AssetExtension}"));
        }

        // ---- Previews ----

        [Test]
        public void PreviewTargets_ArePreviewNodesWithSomethingWiredIn_ThenEveryOutput()
        {
            var (graph, noise, output) = NoiseIntoOutput("Targets");
            var second = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Set(second, "Suffix", "Mask");
            var unwired = NoiseGraphAuthoring.Add<PreviewNode>(graph);
            var named = NoiseGraphAuthoring.Add<PreviewNode>(graph);
            var unnamed = NoiseGraphAuthoring.Add<PreviewNode>(graph);
            Set(named, "Label", "Cracks");
            Wire(graph, noise, named, NoiseGraphNode.InPort);
            Wire(graph, noise, unnamed, NoiseGraphNode.InPort);

            List<NoisePreviewTarget> targets = graph.PreviewTargets();
            Assert.AreEqual(4, targets.Count, "The Preview node with nothing wired in isn't offered.");
            Assert.AreEqual("Cracks", targets[0].Label);
            Assert.AreEqual("Preview 2", targets[1].Label);
            Assert.AreEqual("Output", targets[2].Label);
            Assert.AreEqual("Output: Mask", targets[3].Label);
            Assert.AreEqual(output, targets[0].Output, "A Preview node is evaluated at the first Output's size.");
            Assert.AreEqual(second, targets[3].Output);
            Assert.IsNotNull(unwired);
        }

        [Test]
        public void PreviewNode_InRgba_ShowsItsChannelsInColour()
        {
            NoiseGraph graph = NewGraph("ColourPreview");
            var preview = NoiseGraphAuthoring.Add<PreviewNode>(graph);
            Option(preview, "Channels", ChannelMode.RGBA);
            float[] values = { 0.2f, 0.4f, 0.6f };
            string[] ports = { "R", "G", "B" };
            for (int i = 0; i < 3; i++)
            {
                var constant = NoiseGraphAuthoring.Add<ConstantNode>(graph);
                Set(constant, "Value", values[i]);
                Wire(graph, constant, preview, ports[i]);
            }
            Assert.IsTrue(preview.HasInput);
            foreach (float4 pixel in Pixels(preview, NoiseGraphContext.For(null, 0)))
            {
                Assert.AreEqual(0.2f, pixel.x, 1e-6f);
                Assert.AreEqual(0.4f, pixel.y, 1e-6f);
                Assert.AreEqual(0.6f, pixel.z, 1e-6f);
                Assert.AreEqual(1f, pixel.w, 1e-6f, "An unwired alpha is opaque.");
            }
        }

        // ---- Caching ----

        [Test]
        public void Cache_GivesTheSameImage_AndOnlyReworksWhatAnEditAffects()
        {
            NoiseGraph graph = NewGraph("Cache");
            var below = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var above = NoiseGraphAuthoring.Add<NoiseNode>(graph);
            var blend = NoiseGraphAuthoring.Add<BlendNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._32);
            Set(above, "Seed", 7);
            Wire(graph, below, blend, "Base");
            Wire(graph, above, blend, "Layer");
            Wire(graph, blend, output, NoiseGraphNode.InPort);

            using var cache = new NoiseGraphCache();
            float4[] Render(out int reworked)
            {
                cache.Begin();
                using NativeArray<float4> pixels = NoiseGraphEvaluator.RenderCell(output, output, 0, Allocator.TempJob, null, out reworked, cache);
                cache.Trim();
                return pixels.ToArray();
            }

            float4[] uncached = Cell(output, 0);
            Assert.Less(LargestDifference(uncached, Render(out int first)), 1e-7f);
            Assert.AreEqual(3, first, "Nothing is cached the first time.");

            Assert.Less(LargestDifference(uncached, Render(out int second)), 1e-7f);
            Assert.AreEqual(0, second, "Nothing changed, so nothing is reworked.");

            Set(above, "Seed", 99);
            float4[] edited = Render(out int third);
            Assert.AreEqual(2, third, "Only the edited noise and the Blend after it are reworked.");
            Assert.Less(LargestDifference(Cell(output, 0), edited), 1e-7f, "The cached result must match a fresh one after an edit.");
            Assert.Greater(LargestDifference(uncached, edited), 0.01f);

            Set(above, "Seed", 7);
            Assert.Less(LargestDifference(uncached, Render(out int fourth)), 1e-7f);
            Assert.AreEqual(0, fourth, "Going back to earlier settings finds the earlier results.");
        }

        [Test]
        public void Cache_OverItsBudget_DropsWhatWasUsedLongestAgo()
        {
            var (_, noise, output) = NoiseIntoOutput("CacheBudget");
            using var cache = new NoiseGraphCache { Budget = 32 * 32 * sizeof(float) * 2 };
            for (int seed = 0; seed < 6; seed++)
            {
                Set(noise, "Seed", seed);
                cache.Begin();
                NoiseGraphEvaluator.RenderCell(output, output, 0, Allocator.TempJob, null, out _, cache).Dispose();
                cache.Trim();
            }
            Assert.LessOrEqual(cache.Bytes, cache.Budget);
            Assert.AreEqual(2, cache.Count);
        }

        // ---- Subgraphs ----

        static IPort Labelled(IEnumerable<IPort> ports, string label)
        {
            foreach (IPort port in ports)
                if (port.DisplayName == label || port.Name == label) return port;
            Assert.Fail($"No port labelled {label}.");
            return null;
        }

        static IPort FirstInput(INode node)
        {
            foreach (IPort port in node.GetInputPorts()) return port;
            Assert.Fail("The node has no inputs.");
            return null;
        }

        [Test]
        public void Subgraph_TakesAnImageAndANumberIn_AndSendsAnImageOut_SeparatelyForEachUse()
        {
            // A subgraph that multiplies its Image by its Amount.
            NoiseGraph dimmer = NewGraph("Dimmer");
            IVariable image = dimmer.CreateVariable("Image", typeof(NoiseField), null, VariableKind.Input);
            IVariable amount = dimmer.CreateVariable("Amount", 0.5f, VariableKind.Input);
            IVariable result = dimmer.CreateVariable("Result", typeof(NoiseField), null, VariableKind.Output);
            IVariableNode imageNode = dimmer.AddVariableNode(image, Vector2.zero);
            IVariableNode amountNode = dimmer.AddVariableNode(amount, Vector2.zero);
            IVariableNode resultNode = dimmer.AddVariableNode(result, Vector2.zero);
            var multiply = NoiseGraphAuthoring.Add<MathNode>(dimmer);
            Option(multiply, "Operation", NoiseMathOperation.Multiply);
            Assert.IsTrue(dimmer.Connect(imageNode.GetOutputPort(0), multiply.GetInputPortByName("A")));
            Assert.IsTrue(dimmer.Connect(amountNode.GetOutputPort(0), multiply.GetInputPortByName("B Value")));
            Assert.IsTrue(dimmer.Connect(multiply.GetOutputPortByName(NoiseGraphNode.OutPort), FirstInput(resultNode)));
            Assert.IsTrue(dimmer.IsSubgraph);
            var warnings = new List<string>();
            dimmer.Warnings(warnings);
            Assert.IsEmpty(warnings, "A subgraph doesn't need an Output node.");
            GraphDatabase.SaveGraph(dimmer);

            // Noise through the subgraph twice, at a quarter and then a half.
            var (graph, noise, output) = NoiseIntoOutput("UsesDimmer");
            float4[] plain = Cell(output, 0);
            graph.Disconnect(noise.GetOutputPortByName(NoiseGraphNode.OutPort), output.GetInputPortByName(NoiseGraphNode.InPort));
            INode quarter = (INode)graph.AddSubgraphNode(dimmer, Vector2.zero);
            INode half = (INode)graph.AddSubgraphNode(dimmer, Vector2.zero);
            Assert.IsTrue(Labelled(quarter.GetInputPorts(), "Amount").TrySetValue(0.25f));
            Assert.IsTrue(graph.Connect(noise.GetOutputPortByName(NoiseGraphNode.OutPort), Labelled(quarter.GetInputPorts(), "Image")));
            Assert.IsTrue(graph.Connect(Labelled(quarter.GetOutputPorts(), "Result"), Labelled(half.GetInputPorts(), "Image")));
            Assert.IsTrue(graph.Connect(Labelled(half.GetOutputPorts(), "Result"), output.GetInputPortByName(NoiseGraphNode.InPort)));

            float4[] dimmed = Cell(output, 0);
            float brightest = 0f;
            for (int i = 0; i < plain.Length; i++)
            {
                // The second use has no Amount of its own, so it uses the subgraph's default of 0.5.
                Assert.AreEqual(plain[i].x * 0.25f * 0.5f, dimmed[i].x, 1e-6f);
                brightest = math.max(brightest, plain[i].x);
            }
            Assert.Greater(brightest, 0.2f, "The test needs an image that isn't black.");

            using var cache = new NoiseGraphCache();
            cache.Begin();
            using NativeArray<float4> cached = NoiseGraphEvaluator.RenderCell(output, output, 0, Allocator.TempJob, null, out _, cache);
            Assert.Less(LargestDifference(dimmed, cached.ToArray()), 1e-7f, "Each use of a subgraph is cached under its own inputs.");

            int before = graph.StateHash();
            Assert.IsTrue(Labelled(quarter.GetInputPorts(), "Amount").TrySetValue(0.75f));
            Assert.AreNotEqual(before, graph.StateHash(), "The preview has to notice a change to a subgraph node's values.");
        }

        // ---- Describing and editing from plain data, as the noisegraph commands do ----

        [Test]
        public void Describer_SetsOptionsAndSettingsByName_FromPlainData()
        {
            var (graph, noise, _) = NoiseIntoOutput("DescriberSet");
            Assert.IsTrue(NoiseGraphDescriber.Set(noise, "type", "worley", out string error), error);
            Assert.IsTrue(NoiseGraphDescriber.Set(noise, "Worley Mode", "F2MinusF1", out error), error);
            Assert.IsTrue(NoiseGraphDescriber.Set(noise, "frequency", 6L, out error), error);
            Assert.IsTrue(NoiseGraphDescriber.Set(noise, "Remap Min", 0.25, out error), error);
            Assert.IsTrue(NoiseGraphDescriber.Set(noise, "Invert", true, out error), error);
            Assert.AreEqual(WorleyMode.F2MinusF1, noise.Setting("Worley Mode", WorleyMode.F1));
            Assert.AreEqual(6, noise.Setting("Frequency", 0));
            Assert.AreEqual(0.25f, noise.Setting("Remap Min", 0f), 1e-6f);
            Assert.IsTrue(noise.Setting("Invert", false));

            var shape = NoiseGraphAuthoring.Add<ShapeNode>(graph);
            Assert.IsTrue(NoiseGraphDescriber.Set(shape, "Size", new List<object> { 0.5, 0.25 }, out error), error);
            Assert.AreEqual(new Vector2(0.5f, 0.25f), shape.Setting("Size", Vector2.zero));

            var output = graph.FindOutput();
            Assert.IsTrue(NoiseGraphDescriber.Set(output, "Size", 128L, out error), error);
            Assert.AreEqual(128, output.Size, "A size is a choice named by its number.");

            var curve = NoiseGraphAuthoring.Add<CurveOverCycleNode>(graph);
            var keys = new List<object> { new List<object> { 0.0, 0.0 }, new List<object> { 0.5, 1.0 }, new List<object> { 1.0, 0.0 } };
            Assert.IsTrue(NoiseGraphDescriber.Set(curve, "Curve", keys, out error), error);
            Assert.AreEqual(1f, curve.Setting<AnimationCurve>("Curve", null).Evaluate(0.5f), 1e-5f);
        }

        [Test]
        public void Describer_RefusesWhatDoesNotFit_AndSaysWhy()
        {
            var (_, noise, output) = NoiseIntoOutput("DescriberRefuses");
            Assert.IsFalse(NoiseGraphDescriber.Set(noise, "Frequenzy", 2L, out string error));
            StringAssert.Contains("Frequency", error, "The message lists what the node does have.");
            Assert.IsFalse(NoiseGraphDescriber.Set(noise, "Type", "Purlin", out error));
            StringAssert.Contains("Perlin", error, "The message lists the choices.");
            Assert.IsFalse(NoiseGraphDescriber.Set(noise, "Frequency", "lots", out error));
            Assert.IsFalse(NoiseGraphDescriber.Set(output, "In", 1L, out error));
            StringAssert.Contains("wire", error);
        }

        [Test]
        public void Describer_DescribesNodesWiresAndWhatBakes()
        {
            var (graph, noise, output) = NoiseIntoOutput("Described");
            Set(noise, "Frequency", 7);
            Dictionary<string, object> described = NoiseGraphDescriber.Graph(graph, $"{Folder}/Described.{NoiseGraph.AssetExtension}");

            var nodes = (List<object>)described["nodes"];
            Assert.AreEqual(2, nodes.Count);
            var first = (Dictionary<string, object>)nodes[0];
            Assert.AreEqual("Noise", first["type"]);
            bool foundFrequency = false;
            foreach (Dictionary<string, object> input in (List<object>)first["inputs"])
            {
                if ((string)input["name"] != "Frequency") continue;
                foundFrequency = true;
                Assert.AreEqual(7, input["value"]);
            }
            Assert.IsTrue(foundFrequency);

            var second = (Dictionary<string, object>)nodes[1];
            Assert.AreEqual("Output", second["type"]);
            var wire = (Dictionary<string, object>)((Dictionary<string, object>)((List<object>)second["inputs"])[0])["from"];
            Assert.AreEqual(0, wire["node"]);
            Assert.AreEqual("Out", wire["port"]);

            var outputs = (List<object>)described["outputs"];
            Assert.AreEqual($"{Folder}/Described.png", ((Dictionary<string, object>)outputs[0])["bakesTo"]);
            Assert.IsEmpty((List<string>)described["errors"]);
            Assert.IsNotNull(output);
        }

        [Test]
        public void Describer_Render_WritesAPng_AndMeasuresIt()
        {
            var (graph, noise, output) = NoiseIntoOutput("Rendered");
            string path = "Temp/NoiseGraphTests/Rendered.png";
            NoiseGraphDescriber.RenderResult result = NoiseGraphDescriber.Render(graph, null, null, 0, path);
            Assert.AreEqual("Output", result.Shows);
            Assert.AreEqual(32, result.Width);
            Assert.AreEqual(32, PngWidth(path));

            float min = 1f, max = 0f;
            double total = 0;
            float4[] pixels = Cell(output, 0);
            foreach (float4 pixel in pixels)
            {
                min = math.min(min, pixel.x);
                max = math.max(max, pixel.x);
                total += pixel.x;
            }
            Assert.AreEqual(min, result.Min[0], 1e-6f);
            Assert.AreEqual(max, result.Max[0], 1e-6f);
            Assert.AreEqual((float)(total / pixels.Length), result.Average[0], 1e-5f);

            // Any node with an image output can be looked at, not only the Output.
            NoiseGraphDescriber.RenderResult node = NoiseGraphDescriber.Render(graph, noise, null, 0, "Temp/NoiseGraphTests/RenderedNode.png");
            Assert.AreEqual("Noise.Out", node.Shows);
            Assert.AreEqual(result.Max[0], node.Max[0], 1e-6f, "The Output shows the noise unchanged.");

            var curve = NoiseGraphAuthoring.Add<CurveOverCycleNode>(graph);
            Assert.Throws<InvalidOperationException>(() => NoiseGraphDescriber.Render(graph, curve, null, 0, "Temp/NoiseGraphTests/Never.png"));
        }

        // ---- Templates ----

        static readonly string[] BuiltInTemplates =
            { "Tileable Noise", "Cells", "Domain Warp", "Smoke Flipbook", "Height And Normal", "Cloud Volume", "Radial Burst", "Splatter", "Layered Noise" };

        [Test]
        public void Templates_BuiltInOnesAreFoundAndBakeWithoutErrors()
        {
            var found = new List<string>();
            foreach (NoiseGraphTemplates.Template template in NoiseGraphTemplates.All())
                if (template.IsBuiltIn) found.Add(template.Name);
            foreach (string name in BuiltInTemplates)
            {
                Assert.Contains(name, found);
                string path = NoiseGraphTemplates.Find(name.ToLowerInvariant());
                Assert.AreEqual($"{NoiseGraphTemplates.BuiltInFolder}/{name}.{NoiseGraph.AssetExtension}", path, "Found by name, case ignored.");
                var graph = GraphDatabase.LoadGraph<NoiseGraph>(path);
                Assert.IsNotNull(graph, name);
                var problems = new List<string>();
                graph.Validate(problems);
                CollectionAssert.IsEmpty(problems, name);
                Assert.IsNotNull(graph.FindOutput(), name);
            }
            Assert.IsNull(NoiseGraphTemplates.Find("No Such Template"));
        }

        [Test]
        public void Templates_ANewGraphIsACopyWithoutTheTemplateLabel()
        {
            string template = NoiseGraphTemplates.Find("Domain Warp");
            string path = $"{Folder}/FromTemplate.{NoiseGraph.AssetExtension}";
            NoiseGraph created = NoiseGraphTemplates.Create(path, template);
            Assert.IsNotNull(created);
            Assert.IsFalse(NoiseGraphTemplates.IsTemplate(path), "The copy isn't offered as a template itself.");
            Assert.IsTrue(NoiseGraphTemplates.IsTemplate(template), "The template is left as it was.");

            var original = GraphDatabase.LoadGraph<NoiseGraph>(template);
            Assert.AreEqual(new List<INode>(original.GetNodes()).Count, new List<INode>(created.GetNodes()).Count);
            Assert.Less(LargestDifference(Cell(original.FindOutput(), 0), Cell(created.FindOutput(), 0)), 1e-7f, "It bakes the same image.");

            // Editing the copy doesn't touch the template.
            NoiseGraphAuthoring.Add<OutputNode>(created);
            Assert.AreEqual(new List<INode>(original.GetNodes()).Count + 1, new List<INode>(created.GetNodes()).Count);
        }

        [Test]
        public void Templates_ACopyOfLayeredNoiseStillUsesThePackagesSubgraph()
        {
            string template = NoiseGraphTemplates.Find("Layered Noise");
            NoiseGraph created = NoiseGraphTemplates.Create($"{Folder}/Layered.{NoiseGraph.AssetExtension}", template);
            Assert.IsNotNull(created);

            int uses = 0;
            foreach (INode node in created.GetNodes())
            {
                if (node is not ISubgraphNode subgraph) continue;
                uses++;
                Assert.IsNotNull(subgraph.GetSubgraph(), "The copy's subgraph is found.");
                Assert.AreEqual($"{NoiseGraphTemplates.BuiltInFolder}/Subgraphs/Dimmer.{NoiseGraph.AssetExtension}", GraphDatabase.GetGraphAssetPath(subgraph.GetSubgraph()));
            }
            Assert.AreEqual(2, uses);

            var original = GraphDatabase.LoadGraph<NoiseGraph>(template);
            float4[] image = Cell(created.FindOutput(), 0);
            Assert.Less(LargestDifference(Cell(original.FindOutput(), 0), image), 1e-7f, "It bakes the same image.");
            float darkest = 1f, brightest = 0f;
            foreach (float4 pixel in image)
            {
                darkest = math.min(darkest, pixel.x);
                brightest = math.max(brightest, pixel.x);
            }
            Assert.Greater(brightest - darkest, 0.2f, "The image isn't flat, so the subgraphs passed something on.");
        }

        [Test]
        public void Templates_NoTemplateMakesAnEmptyGraph()
        {
            NoiseGraph created = NoiseGraphTemplates.Create($"{Folder}/Blank.{NoiseGraph.AssetExtension}", null);
            Assert.IsNotNull(created);
            CollectionAssert.IsEmpty(new List<INode>(created.GetNodes()));
        }

        [Test]
        public void Templates_AGraphCanBeSavedAsATemplateAndRemoved()
        {
            (NoiseGraph graph, _, _) = NoiseIntoOutput("ToBeTemplate");
            GraphDatabase.SaveGraph(graph);
            bool folderExisted = AssetDatabase.IsValidFolder(NoiseGraphTemplates.UserFolder);
            string saved = NoiseGraphTemplates.SaveAsTemplate($"{Folder}/ToBeTemplate.{NoiseGraph.AssetExtension}", "__Test Template");
            try
            {
                Assert.AreEqual($"{NoiseGraphTemplates.UserFolder}/__Test Template.{NoiseGraph.AssetExtension}", saved);
                Assert.IsTrue(NoiseGraphTemplates.IsTemplate(saved));
                Assert.IsFalse(NoiseGraphTemplates.IsTemplate($"{Folder}/ToBeTemplate.{NoiseGraph.AssetExtension}"), "The original isn't made a template.");
                Assert.AreEqual(saved, NoiseGraphTemplates.Find("__test template"));
                Assert.IsFalse(NoiseGraphTemplates.All().Find(t => t.Path == saved).IsBuiltIn);

                // Saving again under the same name doesn't overwrite the first.
                string second = NoiseGraphTemplates.SaveAsTemplate($"{Folder}/ToBeTemplate.{NoiseGraph.AssetExtension}", "__Test Template");
                Assert.AreNotEqual(saved, second);
                AssetDatabase.DeleteAsset(second);

                NoiseGraphTemplates.SetLabel(saved, false);
                Assert.IsFalse(NoiseGraphTemplates.IsTemplate(saved));
                Assert.IsNull(NoiseGraphTemplates.Find("__Test Template"));
            }
            finally
            {
                if (saved != null) AssetDatabase.DeleteAsset(saved);
                if (!folderExisted) AssetDatabase.DeleteAsset(NoiseGraphTemplates.UserFolder);
            }
        }

        [Test]
        public void NodeTypes_CanAllBeFoundByTheirMenuName()
        {
            Assert.Greater(NoiseGraphNodeTypes.All.Count, 15);
            foreach (Type type in NoiseGraphNodeTypes.All)
                Assert.AreEqual(type, NoiseGraphNodeTypes.Find(NoiseGraphNodeTypes.TitleOf(type)), NoiseGraphNodeTypes.TitleOf(type));
            Assert.AreEqual(typeof(RadialFalloffNode), NoiseGraphNodeTypes.Find("radial falloff"));
            Assert.AreEqual(typeof(Shape3DNode), NoiseGraphNodeTypes.Find("Shape3D"));
            Assert.IsNull(NoiseGraphNodeTypes.Find("Nonsense"));
        }

        // ---- Remap modes ----

        /// <summary>A Remap between a Noise node and the Output.</summary>
        static (NoiseGraph graph, RemapNode remap, OutputNode output) RemapGraph(string name)
        {
            var (graph, noise, output) = NoiseIntoOutput(name);
            var remap = NoiseGraphAuthoring.Add<RemapNode>(graph);
            graph.Disconnect(noise.GetOutputPortByName(NoiseGraphNode.OutPort), output.GetInputPortByName(NoiseGraphNode.InPort));
            Wire(graph, noise, remap, NoiseGraphNode.InPort);
            Wire(graph, remap, output, NoiseGraphNode.InPort);
            return (graph, remap, output);
        }

        [Test]
        public void Remap_StartsInMinMaxMode_WithSmoothRangeAndNoCurve()
        {
            var (_, remap, _) = RemapGraph("RemapDefault");
            Assert.AreEqual(NoiseRemapMode.MinMax, remap.Option("Mode", NoiseRemapMode.Curve));
            Assert.IsNotNull(remap.GetInputPortByName("Smooth Range"));
            Assert.IsNull(remap.GetInputPortByName("Curve"));

            Option(remap, "Mode", NoiseRemapMode.Curve);
            Assert.IsNull(remap.GetInputPortByName("Smooth Range"), "Curve mode doesn't show Smooth Range.");
            Assert.IsNotNull(remap.GetInputPortByName("Curve"));
            Assert.IsNotNull(remap.GetInputPortByName("Min"), "Min and Max still set which values the curve spans.");
            Assert.IsNotNull(remap.GetInputPortByName("Max"));
        }

        [Test]
        public void Remap_CurveMode_WithAStraightLine_MatchesMinMax()
        {
            var (_, remap, output) = RemapGraph("RemapStraight");
            Set(remap, "Min", 0.3f);
            Set(remap, "Max", 0.7f);
            float4[] minMax = Cell(output, 0);

            Option(remap, "Mode", NoiseRemapMode.Curve);
            float4[] curve = Cell(output, 0);
            Assert.Less(LargestDifference(minMax, curve), 1e-4f, "The default curve is a straight line from 0 to 1.");

            float lowest = 1f, highest = 0f;
            foreach (float4 pixel in curve)
            {
                lowest = math.min(lowest, pixel.x);
                highest = math.max(highest, pixel.x);
            }
            Assert.AreEqual(0f, lowest, 1e-6f, "The test needs an image that the range clips.");
            Assert.AreEqual(1f, highest, 1e-6f);
        }

        [TestCase(0.25f, 0f, 1f, 0.75f)]
        [TestCase(0.25f, 0f, 0.5f, 0.5f)]
        [TestCase(-1f, 0f, 1f, 1f)]
        [TestCase(2f, 0f, 1f, 0f)]
        [TestCase(0.4f, 0.5f, 0.5f, 1f)]
        [TestCase(0.6f, 0.5f, 0.5f, 0f)]
        public void Remap_CurveMode_LooksTheStretchedValueUpOnTheCurve(float value, float min, float max, float expected)
        {
            NoiseGraph graph = NewGraph("RemapCurve");
            var constant = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var remap = NoiseGraphAuthoring.Add<RemapNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._16);
            Option(remap, "Mode", NoiseRemapMode.Curve);
            Set(constant, "Value", value);
            Set(remap, "Min", min);
            Set(remap, "Max", max);
            // Falls from white at Min to black at Max; outside the range the ends hold.
            Set(remap, "Curve", AnimationCurve.Linear(0f, 1f, 1f, 0f));
            Wire(graph, constant, remap, NoiseGraphNode.InPort);
            Wire(graph, remap, output, NoiseGraphNode.InPort);
            foreach (float4 pixel in Cell(output, 0)) Assert.AreEqual(expected, pixel.x, 1e-3f);
        }

        [Test]
        public void Remap_CurveMode_KeepsKeysPastBlackAndWhite()
        {
            NoiseGraph graph = NewGraph("RemapOvershoot");
            var constant = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            var remap = NoiseGraphAuthoring.Add<RemapNode>(graph);
            var output = NoiseGraphAuthoring.Add<OutputNode>(graph);
            Option(output, "Size", TextureSize._16);
            Option(remap, "Mode", NoiseRemapMode.Curve);
            Set(constant, "Value", 1f);
            Set(remap, "Curve", AnimationCurve.Linear(0f, 0f, 1f, 2f));
            Wire(graph, constant, remap, NoiseGraphNode.InPort);
            Wire(graph, remap, output, NoiseGraphNode.InPort);
            using var evaluator = new NoiseGraphEvaluator(NoiseGraphContext.For(output, 0));
            foreach (float v in evaluator.FieldInput(output, NoiseGraphNode.InPort, 0f)) Assert.AreEqual(2f, v, 1e-3f);
        }

        [Test]
        public void Remap_SwitchingModes_KeepsTheHiddenCurveAndSmoothRange()
        {
            var (graph, remap, output) = RemapGraph("RemapKeeps");
            Set(remap, "Smooth Range", true);
            Assert.IsTrue(remap.Setting("Smooth Range", false));

            Option(remap, "Mode", NoiseRemapMode.Curve);
            var steps = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 0.2f), new Keyframe(1f, 1f));
            Set(remap, "Curve", steps);
            int before = graph.StateHash();
            AnimationCurve kept = remap.Setting<AnimationCurve>("Curve", null);
            Assert.AreEqual(0.2f, kept.Evaluate(0.5f), 1e-5f);

            Option(remap, "Mode", NoiseRemapMode.MinMax);
            Assert.IsTrue(remap.Setting("Smooth Range", false), "Smooth Range comes back as it was.");
            Option(remap, "Mode", NoiseRemapMode.Curve);
            Assert.AreEqual(0.2f, remap.Setting<AnimationCurve>("Curve", null).Evaluate(0.5f), 1e-5f, "The curve comes back as it was.");
            Assert.AreEqual(3, remap.Setting<AnimationCurve>("Curve", null).length);
            Assert.AreEqual(before, graph.StateHash());

            // The preview and the cache notice an edit to the curve.
            Set(remap, "Curve", AnimationCurve.Linear(0f, 1f, 1f, 0f));
            Assert.AreNotEqual(before, graph.StateHash());
            using var cache = new NoiseGraphCache();
            cache.Begin();
            NoiseGraphEvaluator.RenderCell(output, output, 0, Allocator.TempJob, null, out _, cache).Dispose();
            Set(remap, "Curve", AnimationCurve.Linear(0f, 0f, 1f, 1f));
            cache.Begin();
            using NativeArray<float4> cached = NoiseGraphEvaluator.RenderCell(output, output, 0, Allocator.TempJob, null, out int reworked, cache);
            Assert.AreEqual(1, reworked, "Only the Remap is reworked; the Noise before it comes from the cache.");
            Assert.Less(LargestDifference(Cell(output, 0), cached.ToArray()), 1e-7f);
        }

        [Test]
        public void Describer_SetsARemapCurveFromKeys()
        {
            var (_, remap, _) = RemapGraph("RemapDescribed");
            Assert.IsTrue(NoiseGraphDescriber.Set(remap, "Mode", "Curve", out string error), error);
            var keys = new List<object> { new List<object> { 0.0, 0.0 }, new List<object> { 1.0, 0.5 } };
            Assert.IsTrue(NoiseGraphDescriber.Set(remap, "Curve", keys, out error), error);
            Assert.AreEqual(0.5f, remap.Setting<AnimationCurve>("Curve", null).Evaluate(1f), 1e-5f);
            Assert.IsFalse(NoiseGraphDescriber.Set(remap, "Smooth Range", true, out error), "Smooth Range isn't on the node in Curve mode.");
        }

        // ---- Normal In and Flowmap In ----

        static List<string> InputNames(INode node)
        {
            var names = new List<string>();
            foreach (IPort port in node.GetInputPorts()) names.Add(port.Name);
            return names;
        }

        static Color32[] PngPixels(string path)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(path)), $"Couldn't read {path}.");
                return texture.GetPixels32();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void Output_HasNormalInAndFlowmapIn_RightAfterItsImageInputs()
        {
            var (_, _, output) = NoiseIntoOutput("MapInputs");
            List<string> names = InputNames(output);
            Assert.AreEqual(new[] { "In", "Normal In", "Flowmap In" }, names.GetRange(0, 3));

            Option(output, "Channels", ChannelMode.RGBA);
            Assert.AreEqual(new[] { "R", "G", "B", "A", "Normal In", "Flowmap In" }, InputNames(output).GetRange(0, 6));

            Option(output, "Dimension", NoiseDimension.ThreeD);
            names = InputNames(output);
            Assert.IsFalse(names.Contains("Normal In"), "Normal maps are 2D only.");
            Assert.IsTrue(names.Contains("Flowmap In"));
        }

        [Test]
        public void NormalIn_WhenWired_IsWhatTheNormalMapIsMadeFrom()
        {
            var (graph, _, output) = NoiseIntoOutput("NormalIn");
            Option(output, "Bake Normal Map", true);
            string graphPath = $"{Folder}/NormalIn.{NoiseGraph.AssetExtension}";
            string normalPath = $"{Folder}/NormalIn_NormalOGL.png";

            Assert.IsNotNull(NoiseGraphBaker.Bake(graph, graphPath));
            bool bumpy = false;
            foreach (Color32 pixel in PngPixels(normalPath)) bumpy |= pixel.r < 120 || pixel.r > 136;
            Assert.IsTrue(bumpy, "Unwired, Normal In falls back to In, so the normal map follows the noise.");

            // A flat height gives a normal pointing straight up everywhere, whatever In holds.
            var flat = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            Set(flat, "Value", 0.5f);
            Wire(graph, flat, output, OutputNode.NormalInPort);
            Assert.AreEqual(OutputNode.NormalInPort, output.NormalSource);
            Assert.IsNotNull(NoiseGraphBaker.Bake(graph, graphPath));
            foreach (Color32 pixel in PngPixels(normalPath))
            {
                Assert.AreEqual(128, pixel.r, 1);
                Assert.AreEqual(128, pixel.g, 1);
                Assert.AreEqual(255, pixel.b, 1);
            }

            bool textureVaries = false;
            Color32[] texture = PngPixels($"{Folder}/NormalIn.png");
            foreach (Color32 pixel in texture) textureVaries |= pixel.r != texture[0].r;
            Assert.IsTrue(textureVaries, "The texture itself still comes from In.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FlowmapIn_WhenWired_IsWhatTheFlowMapIsMadeFrom(bool is3D)
        {
            string name = "FlowmapIn" + (is3D ? "3D" : "2D");
            var (graph, _, output) = NoiseIntoOutput(name);
            if (is3D)
            {
                Option(output, "Dimension", NoiseDimension.ThreeD);
                Set(output, "Columns", 4);
                Set(output, "Rows", 2);
            }
            Option(output, "Bake Flow Map", true);
            var flat = NoiseGraphAuthoring.Add<ConstantNode>(graph);
            Wire(graph, flat, output, OutputNode.FlowInPort);
            Assert.IsNotNull(NoiseGraphBaker.Bake(graph, $"{Folder}/{name}.{NoiseGraph.AssetExtension}"));

            // A flat image has no flow, which a PNG stores as 0.5 grey.
            foreach (Color32 pixel in PngPixels($"{Folder}/{name}_Flow.png"))
            {
                Assert.AreEqual(128, pixel.r, 1);
                Assert.AreEqual(128, pixel.g, 1);
                if (is3D) Assert.AreEqual(128, pixel.b, 1);
            }
        }

        [Test]
        public void AutoRemap_LeavesWhatTheNormalMapIsMadeFromAlone()
        {
            var (graph, noise, output) = NoiseIntoOutput("AutoRemapNormalIn");
            var remap = NoiseGraphAuthoring.Add<RemapNode>(graph);
            Set(remap, "Max", 0.5f);
            Wire(graph, noise, remap, NoiseGraphNode.InPort);
            Wire(graph, remap, output, OutputNode.NormalInPort);
            Assert.AreEqual(0, NoiseGraphActions.AutoRemap(graph));
            Assert.AreEqual(0.5f, remap.Setting("Max", 0f), 1e-6f);
        }

        // ---- 30. Upgrading graphs made before the move into Unity Tools ----

        [Test]
        public void Upgrade_RewritesTheOldNamespaceAndAssembly()
        {
            const string old = "type: {class: NoiseNode, ns: NoiseTextures.Graphs, asm: NoiseTextureEditor.Editor}\n" +
                               "type: {class: 'Constant`1[[NoiseTextures.NoiseType, NoiseTextureEditor.Editor]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}\n" +
                               "type: {class: Settings, ns: NoiseTextures, asm: NoiseTextureEditor.Editor}\n";
            Assert.IsTrue(NoiseGraphUpgrade.NeedsUpgrade(old));
            string upgraded = NoiseGraphUpgrade.Upgrade(old);
            Assert.AreEqual("type: {class: NoiseNode, ns: UnityTools.NoiseTextures.Graphs, asm: UnityTools.NoiseTextures}\n" +
                            "type: {class: 'Constant`1[[UnityTools.NoiseTextures.NoiseType, UnityTools.NoiseTextures]]', ns: Unity.GraphToolkit.Editor, asm: UnityEditor.GraphToolkitModule}\n" +
                            "type: {class: Settings, ns: UnityTools.NoiseTextures, asm: UnityTools.NoiseTextures}\n", upgraded);
            Assert.IsFalse(NoiseGraphUpgrade.NeedsUpgrade(upgraded));
            Assert.AreEqual(upgraded, NoiseGraphUpgrade.Upgrade(upgraded), "Upgrading twice changes nothing.");
        }

        [Test]
        public void BuiltInTemplates_AreFoundInThePackage()
        {
            List<NoiseGraphTemplates.Template> builtIn = NoiseGraphTemplates.All().FindAll(t => t.IsBuiltIn);
            Assert.IsNotEmpty(builtIn, $"No templates found in {NoiseGraphTemplates.BuiltInFolder}.");
            foreach (NoiseGraphTemplates.Template template in builtIn)
                Assert.IsFalse(NoiseGraphUpgrade.NeedsUpgrade(File.ReadAllText(FileUtil.GetPhysicalPath(template.Path))), $"{template.Path} still uses the old names.");
        }

        [Test]
        public void TemplateWindow_ClosesFromAKeyWithoutErrors()
        {
            NoiseGraphTemplateWindow.Open();
            NoiseGraphTemplateWindow window = Resources.FindObjectsOfTypeAll<NoiseGraphTemplateWindow>()[0];
            // An exception in OnGUI is logged, which fails the test.
            window.SendEvent(new Event { type = EventType.KeyDown, keyCode = KeyCode.Escape });
            Assert.IsTrue(window == null, "Escape closes the window.");
        }

        // ---- 31. The icon ----

        [Test]
        public void Graphs_AreImportedWithTheNoiseGraphIcon()
        {
            NewGraph("Icon");
            var paths = new List<string> { $"{Folder}/Icon.{NoiseGraph.AssetExtension}" };
            foreach (NoiseGraphTemplates.Template template in NoiseGraphTemplates.All()) paths.Add(template.Path);
            foreach (string path in paths)
            {
                Assert.AreEqual(typeof(NoiseGraphImporter), AssetDatabase.GetImporterType(path), path);
                Assert.IsInstanceOf<NoiseGraphAsset>(AssetDatabase.LoadMainAssetAtPath(path), path);
                Assert.AreEqual(NoiseGraphAsset.IconPath, AssetDatabase.GetAssetPath(AssetDatabase.GetCachedIcon(path)), path);
            }
        }
    }
}
