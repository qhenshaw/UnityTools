using System;
using System.Collections.Generic;
using Unity.GraphToolkit.Editor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>Wire type: one value per pixel (an image of noise, a mask).</summary>
    public sealed class NoiseField { }

    /// <summary>Wire type: where each pixel samples from. Unwired, a node samples straight across the texture.</summary>
    public sealed class NoiseCoordinates { }

    /// <summary>
    /// Base for noise graph nodes. Choices that change which ports a node has (a noise's Type) are node options;
    /// every other setting is a value port with an inline field, so it can also be wired to a constant, a variable,
    /// or (numbers only) a node that changes over a flipbook's loop, such as Curve Over Cycle.
    /// </summary>
    [Serializable]
    internal abstract class NoiseGraphNode : Node
    {
        public const string InPort = "In";
        public const string OutPort = "Out";
        public const string CoordinatesPort = "Coordinates";

        /// <summary>Works out this node's outputs and hands them to the evaluator.</summary>
        internal abstract void Evaluate(NoiseGraphEvaluator e);

        protected static void AddFieldInput(IPortDefinitionContext context, string name, string tooltip = null)
        {
            IInputPortBuilder<NoiseField> builder = context.AddInputPort<NoiseField>(name);
            if (!string.IsNullOrEmpty(tooltip)) builder = builder.WithTooltip(tooltip);
            builder.Build();
        }

        protected static void AddCoordinatesInput(IPortDefinitionContext context)
        {
            context.AddInputPort<NoiseCoordinates>(CoordinatesPort)
                .WithTooltip("Optional. Where each pixel samples from, e.g. from a Warp node. Unwired samples straight across the texture.")
                .Build();
        }

        /// <summary>A setting port with an inline field. One that was hidden comes back with the value it had, not this default.</summary>
        protected void AddSetting<T>(IPortDefinitionContext context, string name, T value, string tooltip = null)
        {
            IInputPortBuilder<T> builder = context.AddInputPort<T>(name).WithDefaultValue(Kept(name, value));
            if (!string.IsNullOrEmpty(tooltip)) builder = builder.WithTooltip(tooltip);
            builder.Build();
        }

        /// <summary>A node option (a dropdown or toggle on the node). One that was hidden comes back with the value it had.</summary>
        protected void AddOption<T>(IOptionDefinitionContext context, string name, T value, string tooltip = null)
        {
            var builder = context.AddOption<T>(name).WithDefaultValue(Kept(OptionKey + name, value));
            if (!string.IsNullOrEmpty(tooltip)) builder = builder.WithTooltip(tooltip);
            builder.Build();
        }

        // Graph Toolkit discards the value of a setting or option that stops being defined (EXR Precision while the
        // file type is PNG, say). The last value read from each is kept here and handed back as its default when it
        // returns. Values are text so the lists serialize whatever the type.
        const string OptionKey = "option:";
        [SerializeField] List<string> _keptNames = new List<string>();
        [SerializeField] List<string> _keptValues = new List<string>();

        void Keep<T>(string key, T value)
        {
            string text = Encode(value);
            if (text == null) return;
            int index = _keptNames.IndexOf(key);
            if (index < 0)
            {
                _keptNames.Add(key);
                _keptValues.Add(text);
            }
            else if (_keptValues[index] != text) _keptValues[index] = text;
        }

        T Kept<T>(string key, T fallback)
        {
            int index = _keptNames.IndexOf(key);
            return index >= 0 && index < _keptValues.Count && TryDecode(_keptValues[index], out T value) ? value : fallback;
        }

        static string Encode<T>(T value)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            switch (value)
            {
                case float f: return f.ToString("R", culture);
                case int i: return i.ToString(culture);
                case bool b: return b ? "1" : "0";
                case Enum e: return System.Convert.ToInt64(e, culture).ToString(culture);
                case Vector2 v: return v.x.ToString("R", culture) + "," + v.y.ToString("R", culture);
                case Vector3 v: return v.x.ToString("R", culture) + "," + v.y.ToString("R", culture) + "," + v.z.ToString("R", culture);
                case string text: return text;
                case AnimationCurve curve:
                    var parts = new List<string> { ((int)curve.preWrapMode).ToString(culture), ((int)curve.postWrapMode).ToString(culture) };
                    foreach (Keyframe key in curve.keys)
                    {
                        parts.Add(key.time.ToString("R", culture));
                        parts.Add(key.value.ToString("R", culture));
                        parts.Add(key.inTangent.ToString("R", culture));
                        parts.Add(key.outTangent.ToString("R", culture));
                        parts.Add(key.inWeight.ToString("R", culture));
                        parts.Add(key.outWeight.ToString("R", culture));
                        parts.Add(((int)key.weightedMode).ToString(culture));
                    }
                    return string.Join(";", parts);
                default: return null;
            }
        }

        static bool TryDecode<T>(string text, out T value)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            object decoded = null;
            Type type = typeof(T);
            if (type == typeof(float)) { if (float.TryParse(text, style, culture, out float f)) decoded = f; }
            else if (type == typeof(int)) { if (int.TryParse(text, style, culture, out int i)) decoded = i; }
            else if (type == typeof(bool)) decoded = text == "1";
            else if (type == typeof(string)) decoded = text;
            else if (type == typeof(AnimationCurve))
            {
                string[] parts = text.Split(';');
                var numbers = new float[parts.Length];
                bool ok = parts.Length >= 2 && (parts.Length - 2) % 7 == 0;
                for (int p = 0; ok && p < parts.Length; p++) ok = float.TryParse(parts[p], style, culture, out numbers[p]);
                if (ok)
                {
                    var keys = new Keyframe[(parts.Length - 2) / 7];
                    for (int k = 0; k < keys.Length; k++)
                    {
                        int at = 2 + k * 7;
                        keys[k] = new Keyframe(numbers[at], numbers[at + 1], numbers[at + 2], numbers[at + 3], numbers[at + 4], numbers[at + 5])
                        {
                            weightedMode = (WeightedMode)(int)numbers[at + 6],
                        };
                    }
                    decoded = new AnimationCurve(keys) { preWrapMode = (WrapMode)(int)numbers[0], postWrapMode = (WrapMode)(int)numbers[1] };
                }
            }
            else if (type.IsEnum) { if (long.TryParse(text, style, culture, out long l)) decoded = Enum.ToObject(type, l); }
            else if (type == typeof(Vector2) || type == typeof(Vector3))
            {
                string[] parts = text.Split(',');
                var numbers = new float[3];
                bool ok = parts.Length == (type == typeof(Vector2) ? 2 : 3);
                for (int p = 0; ok && p < parts.Length; p++) ok = float.TryParse(parts[p], style, culture, out numbers[p]);
                if (ok) decoded = type == typeof(Vector2) ? new Vector2(numbers[0], numbers[1]) : (object)new Vector3(numbers[0], numbers[1], numbers[2]);
            }
            value = decoded is T typed ? typed : default;
            return decoded is T;
        }

        /// <summary>
        /// A setting port's value: its inline field, or the constant or variable wired into it. With an evaluator, a
        /// number can also come from a <see cref="ScalarNode"/>, read at the frame being evaluated.
        /// </summary>
        internal T Setting<T>(string name, T fallback, NoiseGraphEvaluator e = null)
        {
            IPort port = GetInputPortByName(name);
            if (port == null) return fallback;
            if (!port.IsConnected)
            {
                if (!port.TryGetValue(out T own)) return fallback;
                Keep(name, own);
                return own;
            }
            // During an evaluation the evaluator follows the wire, which may lead out of a subgraph or to a number
            // that changes per frame. Outside one, only a constant or a variable's default can be read.
            NoiseGraphEvaluator evaluator = e ?? NoiseGraphEvaluator.Current;
            if (evaluator != null) return evaluator.Value(port, fallback);
            switch (port.FirstConnectedPort?.GetNode())
            {
                case IConstantNode constant: return constant.TryGetValue(out T value) ? value : fallback;
                case IVariableNode variable: return variable.Variable.TryGetDefaultValue(out T initial) ? initial : fallback;
                default: return fallback;
            }
        }

        internal T Option<T>(string name, T fallback)
        {
            INodeOption option = GetNodeOptionByName(name);
            if (option == null || !option.TryGetValue(out T value)) return fallback;
            Keep(OptionKey + name, value);
            return value;
        }
    }

    /// <summary>A node whose output is one number per frame rather than an image, for wiring into number settings.</summary>
    [Serializable]
    internal abstract class ScalarNode : NoiseGraphNode
    {
        /// <summary>The number at the frame the evaluator is working on.</summary>
        internal abstract float Value(NoiseGraphEvaluator e);

        internal sealed override void Evaluate(NoiseGraphEvaluator e) { }
    }

    [Node("Generators", null, "Noise")]
    [Serializable]
    internal class NoiseNode : NoiseGraphNode
    {
        const string TypeOption = "Type";
        const string FractalOption = "Fractal";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, TypeOption, NoiseType.Perlin,
                "Perlin: smooth. Value: blockier. Worley: cellular. Perlin-Worley: cloud base. Simplex: rounder Perlin. Warped: marbled Perlin.");
            AddOption(context, FractalOption, FractalType.FBM,
                "FBM: plain sum of octaves. Ridged: sharp creases. Billow: puffy, rounded shapes.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            NoiseType type = Option(TypeOption, NoiseType.Perlin);
            AddCoordinatesInput(context);
            AddSetting(context, "Frequency", 4, "How many times the base pattern repeats across the texture.");
            AddSetting(context, "Octaves", 4, "1 to 8 layers of finer detail.");
            AddSetting(context, "Lacunarity", 2f, "Frequency multiplier per octave.");
            AddSetting(context, "Gain", 0.5f, "Amplitude multiplier per octave.");
            if (type == NoiseType.Worley)
            {
                AddSetting(context, "Worley Mode", WorleyMode.F1, "F1: nearest point. F2: second nearest. F2 - F1: cell edges. Cell ID: a flat shade per cell.");
                AddSetting(context, "Jitter", 1f, "How far feature points stray from a regular grid, 0 to 1.");
            }
            if (type == NoiseType.Warped)
                AddSetting(context, "Warp Amount", 1f, "How far the noise is pushed around by its own inner noise, in cells.");
            AddSetting(context, "Seed", 1);
            AddSetting(context, "Invert", false);
            AddSetting(context, "Remap Min", 0f, "The value that becomes black.");
            AddSetting(context, "Remap Max", 1f, "The value that becomes white.");
            AddSetting(context, "Smooth Range", false, "Ease the remap with a smoothstep.");
            AddSetting(context, "Evolve", 0f, "Flipbook only. How much the noise changes in place over the loop, churning like smoke. Whole numbers loop seamlessly with Lacunarity 2.");
            AddSetting(context, "Dissolve", 0f, "Erodes the noise away through its dark areas: 0 is as set up, 1 fully black, -1 fully white. Wire a Curve Over Cycle in to animate it.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            NoiseLayer layer = NoiseLayer.Create(
                Option(TypeOption, NoiseType.Perlin),
                Mathf.Max(1, Setting("Frequency", 4)),
                Mathf.Clamp(Setting("Octaves", 4), 1, 8),
                Setting("Seed", 1) + e.Context.SeedOffset,
                Setting("Invert", false));
            layer.fractal = Option(FractalOption, FractalType.FBM);
            layer.lacunarity = Mathf.Clamp(Setting("Lacunarity", 2f, e), 1f, 4f);
            layer.gain = Mathf.Clamp01(Setting("Gain", 0.5f, e));
            layer.worleyMode = Setting("Worley Mode", WorleyMode.F1);
            layer.jitter = Mathf.Clamp01(Setting("Jitter", 1f, e));
            layer.warpAmount = Mathf.Max(0f, Setting("Warp Amount", 1f, e));
            // Outside a flipbook time stands still, and in a volume z is real depth, so Evolve does nothing there.
            layer.evolve = e.Context.IsFlipbook ? Setting("Evolve", 0f) : 0f;
            layer.remap = NoiseGraphEvaluator.Dissolve(
                new Vector2(Setting("Remap Min", 0f, e), Setting("Remap Max", 1f, e)),
                Mathf.Clamp(Setting("Dissolve", 0f, e), -1f, 1f));
            layer.smoothRange = Setting("Smooth Range", false);
            e.SetField(this, OutPort, e.Sample(layer, e.CoordinatesInput(this, CoordinatesPort)));
        }
    }

    [Node("Combine", null, "Blend")]
    [Serializable]
    internal class BlendNode : NoiseGraphNode
    {
        const string ModeOption = "Mode";
        const string BasePort = "Base";
        const string LayerPort = "Layer";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, ModeOption, NoiseBlendMode.Multiply,
                "How Layer combines with Base, as in a paint program.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, BasePort, "The image underneath. Unwired is black.");
            AddFieldInput(context, LayerPort, "The image blended on top. Unwired is white.");
            AddFieldInput(context, "Mask", "Optional. Scales the opacity per pixel: white blends fully, black leaves Base as it is.");
            AddSetting(context, "Opacity", 1f, "0 leaves Base unchanged, 1 applies the blend fully. Wire a Curve Over Cycle in to fade it over a flipbook.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            e.SetField(this, OutPort, e.Blend(e.FieldInput(this, BasePort, 0f), e.FieldInput(this, LayerPort, 1f),
                Option(ModeOption, NoiseBlendMode.Multiply), Setting("Opacity", 1f, e), e.FieldInput(this, "Mask", 1f)));
        }
    }

    [Node("Coordinates", null, "Warp")]
    [Serializable]
    internal class WarpNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddCoordinatesInput(context);
            AddFieldInput(context, "X", "Pushes sideways: white right, black left, mid grey not at all.");
            AddFieldInput(context, "Y", "Pushes vertically: white up, black down, mid grey not at all. Use a noise with a different seed from X.");
            AddFieldInput(context, "Z", "3D only. Pushes through the volume's depth, by the same distance.");
            AddFieldInput(context, "Mask", "Optional. Scales the push per pixel: white pushes fully, black not at all. A Radial Falloff here keeps the warp near the centre.");
            AddSetting(context, "Strength", 0.1f, "How far the push reaches, as a fraction of the texture's width.");
            context.AddOutputPort<NoiseCoordinates>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            e.SetCoordinates(this, OutPort, e.Warp(e.CoordinatesInput(this, CoordinatesPort),
                e.FieldInput(this, "X", 0.5f), e.FieldInput(this, "Y", 0.5f), e.FieldInput(this, "Z", 0.5f),
                e.FieldInput(this, "Mask", 1f), Setting("Strength", 0.1f, e)));
        }
    }

    [Node("Generators", null, "Constant")]
    [Serializable]
    internal class ConstantNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddSetting(context, "Value", 1f, "One flat value for the whole image: 0 is black, 1 is white.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e) => e.SetField(this, OutPort, e.Constant(Setting("Value", 1f, e)));
    }

    [Node("Output", null, "Output")]
    [Serializable]
    internal class OutputNode : NoiseGraphNode
    {
        /// <summary>Unity's largest texture size; an atlas has to fit inside it.</summary>
        public const int MaxAtlasSize = 16384;

        const string ChannelsOption = "Channels";
        const string SizeOption = "Size";
        const string DimensionOption = "Dimension";
        const string LayoutOption = "Layout";
        const string FileTypeOption = "File Type";
        const string SrgbOption = "sRGB";
        const string MipmapsOption = "Generate Mipmaps";
        const string CompressedOption = "Compressed";

        /// <summary>Width and height in pixels: of the texture, or of each frame, variation or slice.</summary>
        internal int Size => (int)Option(SizeOption, TextureSize._256);
        internal bool Grayscale => Option(ChannelsOption, ChannelMode.Grayscale) == ChannelMode.Grayscale;
        internal bool Is3D => Option(DimensionOption, NoiseDimension.TwoD) == NoiseDimension.ThreeD;
        /// <summary>A 2D animation laid out as an atlas of frames.</summary>
        internal bool IsFlipbook => !Is3D && Option(LayoutOption, TextureLayout.Single) == TextureLayout.Flipbook;
        /// <summary>A 2D atlas of variations: every cell the same graph with different seeds.</summary>
        internal bool IsVariationAtlas => !Is3D && Option(LayoutOption, TextureLayout.Single) == TextureLayout.Atlas;
        /// <summary>3D volumes, flipbooks and variation atlases are all atlases of cells.</summary>
        internal bool IsAtlas => Is3D || IsFlipbook || IsVariationAtlas;
        internal int Columns => IsAtlas ? Mathf.Max(1, Setting("Columns", 8)) : 1;
        internal int Rows => IsAtlas ? Mathf.Max(1, Setting("Rows", 8)) : 1;
        /// <summary>How many cells: frames, variations or slices.</summary>
        internal int Depth => Columns * Rows;
        internal int AtlasWidth => Size * Columns;
        internal int AtlasHeight => Size * Rows;
        internal bool TooLarge => AtlasWidth > MaxAtlasSize || AtlasHeight > MaxAtlasSize;
        /// <summary>What one cell is called.</summary>
        internal string CellName => Is3D ? "Slice" : IsFlipbook ? "Frame" : "Cell";

        /// <summary>
        /// What tells this Output's files apart from another's in the same graph: added to the graph's name with an
        /// underscore (Lava + Mask bakes Lava_Mask.png). Empty bakes to the graph's own name.
        /// </summary>
        internal string Suffix => (Setting("Suffix", "") ?? "").Trim();

        /// <summary>The name this Output's texture is baked under, for a graph called graphName.</summary>
        internal string BakeName(string graphName) => Suffix.Length > 0 ? graphName + "_" + Suffix : graphName;

        /// <summary>Unity's largest 3D texture is 2048 on each axis, so a volume can't have more slices than that.</summary>
        public const int MaxVolumeDepth = 2048;

        /// <summary>What Bake will produce.</summary>
        internal string Describe() => Is3D
            ? $"{Size} × {Size} × {Depth} volume ({AtlasWidth} × {AtlasHeight} atlas)"
            : IsFlipbook
                ? $"{Depth} {(Depth == 1 ? "frame" : "frames")} of {Size} × {Size} ({AtlasWidth} × {AtlasHeight} flipbook)"
                : IsVariationAtlas
                    ? $"{Depth} {(Depth == 1 ? "variation" : "variations")} of {Size} × {Size} ({AtlasWidth} × {AtlasHeight} atlas)"
                    : $"{Size} × {Size} texture";

        /// <summary>Reasons the Size, Columns and Rows can't be baked as they are. Empty when they're fine.</summary>
        internal void LayoutErrors(List<string> errors)
        {
            if (TooLarge)
                errors.Add($"The atlas is {AtlasWidth} × {AtlasHeight}, larger than Unity's {MaxAtlasSize}px texture limit. Use fewer columns and rows or a smaller Size.");
            if (Is3D && Depth > MaxVolumeDepth)
                errors.Add($"The volume is {Depth} slices deep, more than Unity's {MaxVolumeDepth} limit for a 3D texture. Use fewer columns and rows.");
        }

        /// <summary>Things about the Size, Columns and Rows that will bake but probably aren't what was meant.</summary>
        internal void LayoutWarnings(List<string> warnings)
        {
            if (!IsAtlas) return;
            if (Depth == 1)
                warnings.Add($"Columns × Rows is 1, so there's only one {CellName.ToLowerInvariant()}. Raise Columns or Rows{(Is3D ? "" : ", or set Layout to Single")}.");
            else if (Is3D && Depth != Size)
                warnings.Add($"The volume is {Depth} slices deep but {Size} wide, so it isn't a cube. Fit To A Cube sets Columns × Rows to {CubeGrid().columns} × {CubeGrid().rows}.");
        }

        /// <summary>True for a volume whose depth differs from its slice size, which Fit To A Cube would change.</summary>
        internal bool CanFitCube => Is3D && Depth != Size;

        /// <summary>The columns and rows that make a volume as deep as it is wide (64 → 8 × 8, 128 → 16 × 8).</summary>
        internal (int columns, int rows) CubeGrid()
        {
            int bits = (int)Math.Round(Math.Log(Size, 2));
            return (1 << ((bits + 1) / 2), 1 << (bits / 2));
        }

        // Settings that only apply some of the time (a PNG's bit depth, a normal map's strength) are ports, so they
        // can appear and disappear with the option they depend on. A hidden one reads as its default.
        const string BitDepthPort = "Bit Depth";
        const string PrecisionPort = "EXR Precision";
        const string NormalOption = "Bake Normal Map";
        const string NormalStrengthPort = "Normal Strength";
        const string HeightChannelPort = "Height Channel";
        const string FlipHeightPort = "Flip Height";
        const string NormalFormatPort = "Normal Format";
        const string FlowOption = "Bake Flow Map";
        const string FlowChannelPort = "Flow Channel";
        const string ReverseFlowPort = "Reverse Flow";

        internal OutputFormat FileType => Option(FileTypeOption, OutputFormat.PNG);
        internal bool Png16Bit => Setting(BitDepthPort, PngBitDepth.Eight) == PngBitDepth.Sixteen;
        internal bool ExrHalf => Setting(PrecisionPort, ExrPrecision.Float) == ExrPrecision.Half;
        internal bool SRGB => Option(SrgbOption, false);
        internal bool GenerateMipmaps => Option(MipmapsOption, true);
        internal bool Compressed => Option(CompressedOption, false);

        /// <summary>Normal maps are baked for 2D textures and flipbooks, not 3D volumes.</summary>
        internal bool CanBakeNormalMap => !Is3D;
        internal bool BakeNormalMap => CanBakeNormalMap && Option(NormalOption, false);
        /// <summary>Height of white above black as a fraction of the texture's width; negative when the height is flipped.</summary>
        internal float NormalHeight => Mathf.Max(Setting(NormalStrengthPort, 4f), 0f) * 0.01f * (Setting(FlipHeightPort, false) ? -1f : 1f);
        internal int HeightChannelIndex => Grayscale ? 0 : (int)Setting(HeightChannelPort, HeightChannel.Red);

        internal const string NormalInPort = "Normal In";
        internal const string FlowInPort = "Flowmap In";

        /// <summary>The input the normal map is worked out from when something is wired into it, else null for the main image.</summary>
        internal string NormalSource => IsWired(NormalInPort) ? NormalInPort : null;
        /// <summary>The input the flow map is worked out from when something is wired into it, else null for the main image.</summary>
        internal string FlowSource => IsWired(FlowInPort) ? FlowInPort : null;

        bool IsWired(string portName) => GetInputPortByName(portName) is IPort port && port.IsConnected;
        internal bool NormalDirectX => Setting(NormalFormatPort, NormalFormat.OpenGL) == NormalFormat.DirectX;
        /// <summary>Normal maps are always PNGs: 16-bit unless the texture itself is an 8-bit PNG.</summary>
        internal bool NormalMap16Bit => FileType == OutputFormat.EXR || Png16Bit;
        internal bool BakeFlowMap => Option(FlowOption, false);
        /// <summary>The channel 2D flow is measured from; 3D RGBA flow uses R, G and B, and grayscale its one channel.</summary>
        internal int FlowChannelIndex => Grayscale ? 0 : (int)Setting(FlowChannelPort, HeightChannel.Red);
        internal bool ReverseFlow => Setting(ReverseFlowPort, false);

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, ChannelsOption, ChannelMode.Grayscale,
                "Grayscale: one image, saved as a single-channel texture. RGBA: a separate image per channel.");
            AddOption(context, SizeOption, TextureSize._256,
                "Width and height in pixels. With a flipbook, atlas or volume, the size of each frame, variation or slice.");
            AddOption(context, DimensionOption, NoiseDimension.TwoD,
                "2D: a flat tileable texture. 3D: a tileable volume, saved as an atlas of slices and imported as a Texture3D.");
            // Options that don't apply to the current choices are left out, so the node only shows what matters.
            // An option reads as its default while it's hidden, and comes back at its default.
            bool is3D = Is3D;
            if (!is3D)
            {
                AddOption(context, LayoutOption, TextureLayout.Single,
                "Single: one texture. Flipbook: a looping sequence of frames in a columns × rows atlas. " +
                                 "Atlas: columns × rows variations of the same graph, each with its own seeds.");
            }
            AddOption(context, FileTypeOption, OutputFormat.PNG,
                "PNG: 8 or 16 bits per channel. EXR: floating point, for smooth gradients with no banding.");
            AddOption(context, SrgbOption, false,
                "Treat the noise as colour, decoded from sRGB by shaders. Off keeps it as linear data, the usual choice for masks and noise.");
            AddOption(context, MipmapsOption, true);
            AddOption(context, CompressedOption, false,
                "Block compression saves memory but adds artifacts that show up when noise is stretched or remapped.");
            // Normal maps are for 2D textures and flipbooks.
            if (!is3D)
            {
                AddOption(context, NormalOption, false,
                "Bake also saves a tangent-space normal map of the image, named with _NormalOGL or _NormalDX.");
            }
            AddOption(context, FlowOption, false,
                "Bake also saves a curl flow map of the image, named with _Flow: swirls that follow its contours. " +
                             "2D: flow in R and G. 3D: x, y and z in RGB, as a Texture3D. PNG packs -1..1 into 0..1; EXR stores signed values.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            if (Grayscale)
            {
                AddFieldInput(context, InPort, "The finished image.");
            }
            else
            {
                AddFieldInput(context, "R", "The red channel. Unwired is 0.");
                AddFieldInput(context, "G", "The green channel. Unwired is 0.");
                AddFieldInput(context, "B", "The blue channel. Unwired is 0.");
                AddFieldInput(context, "A", "The alpha channel. Unwired is 1.");
            }
            // Normal maps are 2D only. Both stay on the node while their Bake toggle is off, so the wire isn't lost,
            // and the preview's Normal and Flow views use them either way.
            if (CanBakeNormalMap)
                AddFieldInput(context, NormalInPort, "Optional. The height the normal map is worked out from: white is high. " +
                                                     "Unwired, the normal map uses " + (Grayscale ? "In." : "the Height Channel."));
            AddFieldInput(context, FlowInPort, "Optional. The image the flow map swirls around. Unwired, the flow map uses " +
                                               (Grayscale ? "In." : Is3D ? "R, G and B." : "the Flow Channel."));
            if (IsAtlas)
            {
                AddSetting(context, "Columns", 8, "Cells per row of the atlas: frames, variations or slices. The count is columns × rows.");
                AddSetting(context, "Rows", 8, "Rows of cells in the atlas, read left to right, top to bottom.");
            }
            if (IsFlipbook)
            {
                AddSetting(context, "Brightness", 1f, "Multiplies every channel of the frame. Wire a Curve Over Cycle in to fade the whole flipbook in and out.");
                AddSetting(context, "Loop Crossfade", 0f, "The last part of the cycle cross-fades into the first frame, hiding the jump that fractional " +
                                                          "Scroll and Evolve values leave. 0 is off, 0.25 blends the last quarter.");
            }

            AddSetting(context, "Suffix", "", "Added to the baked file's name, after an underscore. Leave it empty for the graph's own name; " +
                                              "give each Output its own when a graph has more than one.");
            if (FileType == OutputFormat.EXR)
                AddSetting(context, PrecisionPort, ExrPrecision.Float, "16-bit Half is half the file size, still far finer than 0-1 noise needs.");
            else
                AddSetting(context, BitDepthPort, PngBitDepth.Eight, "Bits per channel of the PNG. 16-bit avoids banding in gentle gradients.");
            if (BakeNormalMap)
            {
                AddSetting(context, NormalStrengthPort, 4f, "How tall the bumps are: the height of white above black, in hundredths of the texture's width (0 to 10).");
                if (!Grayscale) AddSetting(context, HeightChannelPort, HeightChannel.Red, "The channel the normal map treats as height, when nothing is wired into Normal In.");
                AddSetting(context, FlipHeightPort, false, "Invert the height, so dark is high and bright is low: bumps become dents.");
                AddSetting(context, NormalFormatPort, NormalFormat.OpenGL, "Unity and OpenGL tools expect green up (Y+); DirectX tools such as Unreal expect it down (Y-).");
            }
            if (BakeFlowMap)
            {
                if (!Grayscale && !Is3D) AddSetting(context, FlowChannelPort, HeightChannel.Red, "The channel the flow map swirls around, when nothing is wired into Flowmap In.");
                AddSetting(context, ReverseFlowPort, false, "Flip the flow's direction. Off, 2D flow runs anticlockwise round bright spots.");
            }
        }

        internal override void Evaluate(NoiseGraphEvaluator e) { }
    }

    [Node("Output", null, "Preview")]
    [Serializable]
    internal class PreviewNode : NoiseGraphNode
    {
        const string ChannelsOption = "Channels";

        internal bool Grayscale => Option(ChannelsOption, ChannelMode.Grayscale) == ChannelMode.Grayscale;
        /// <summary>What the preview's picker calls this node; empty for a numbered default.</summary>
        internal string Label => (Setting("Label", "") ?? "").Trim();

        /// <summary>True when any image is wired in, which is what makes it a preview worth showing.</summary>
        internal bool HasInput
        {
            get
            {
                foreach (IPort port in GetInputPorts())
                    if (port.DataType == typeof(NoiseField) && port.IsConnected) return true;
                return false;
            }
        }

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, ChannelsOption, ChannelMode.Grayscale,
                "Grayscale: one image. RGBA: a separate image per channel, shown in colour.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            if (Grayscale)
            {
                AddFieldInput(context, InPort, "Wire any image in here to see it in the preview.");
            }
            else
            {
                AddFieldInput(context, "R", "The red channel. Unwired is 0.");
                AddFieldInput(context, "G", "The green channel. Unwired is 0.");
                AddFieldInput(context, "B", "The blue channel. Unwired is 0.");
                AddFieldInput(context, "A", "The alpha channel. Unwired is 1.");
            }
            AddSetting(context, "Label", "", "A name for this preview in the preview panel's picker.");
        }

        internal override void Evaluate(NoiseGraphEvaluator e) { }
    }
}
