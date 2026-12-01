using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace UnityTools.NoiseTextures
{
    public enum NoiseDimension
    {
        [InspectorName("2D")] TwoD,
        [InspectorName("3D")] ThreeD,
    }

    /// <summary>New types go at the end so saved assets keep theirs.</summary>
    /// <summary>How a 2D texture is laid out: one texture, a flipbook of frames over time, or an atlas of variations.</summary>
    public enum TextureLayout { Single, Flipbook, Atlas }

    public enum NoiseType { Perlin, Value, Worley, PerlinWorley, Simplex, Warped }
    public enum FractalType { FBM, Ridged, Billow }
    public enum WorleyMode { F1, F2, F2MinusF1, [InspectorName("Cell ID")] CellID }
    public enum ChannelMode { Grayscale, RGBA }
    public enum OutputFormat { PNG, EXR }

    /// <summary>Bits per channel in a PNG.</summary>
    public enum PngBitDepth
    {
        [InspectorName("8-bit")] Eight,
        [InspectorName("16-bit")] Sixteen,
    }

    /// <summary>Floating-point precision in an EXR. Float comes first so assets saved before the choice existed keep it.</summary>
    public enum ExrPrecision
    {
        [InspectorName("32-bit Float")] Float,
        [InspectorName("16-bit Half")] Half,
    }

    /// <summary>A base volume for 3D noise, whose edge is pushed in and out by noise to make a mask.</summary>
    public enum ShapeType { None, Sphere, Box, Cylinder, Torus }

    /// <summary>
    /// A base shape for 2D noise, whose edge is pushed in and out by noise to make a mask.
    /// Gradients are soft ramps rather than hard-edged shapes; edge noise warps them.
    /// </summary>
    public enum Shape2DType { None, Circle, Box, Ring, LinearGradient, RadialGradient }

    /// <summary>How a shape's edge noise is laid out.</summary>
    public enum EdgeNoiseMode { Uniform, Radial }

    /// <summary>
    /// A base shape for one channel, with its edge broken up by noise: a 2D shape for 2D noise, or a 3D shape
    /// for volumetric cloud masks. Sizes are fractions of the texture: 1 reaches its side.
    /// </summary>
    [Serializable]
    public struct NoiseShape
    {
        [Tooltip("A 3D base shape whose edge is broken up by noise. None leaves this channel as plain tiling noise.")]
        public ShapeType type;
        [Tooltip("A 2D base shape whose edge is broken up by noise. None leaves this channel as plain tiling noise.")]
        public Shape2DType type2D;
        [Tooltip("How the shape mask combines with this channel's noise, like a layer blended on top. " +
                 "Multiply cuts the noise to the shape; Normal at full opacity writes the mask itself into the channel.")]
        public NoiseBlendMode blendMode;
        [Tooltip("0 leaves the noise unchanged, 1 applies the blend fully.")]
        [Range(0f, 1f)] public float opacity;
        [Tooltip("Half-size of the shape on each axis, as a fraction of the volume. 1 touches the volume's sides. " +
                 "Torus: X/Z is the outer radius of the ring.")]
        public Vector3 size;
        [Tooltip("Half-width and half-height of the shape, as a fraction of the texture. 1 touches its sides. " +
                 "Ring: the outer radius. Radial Gradient: where it fades to black.")]
        public Vector2 size2D;
        [Tooltip("Box and Cylinder. Rounds the edges and corners.")]
        [Range(0f, 1f)] public float roundness;
        [Tooltip("Torus and Ring. Thickness of the ring, as a fraction of its radius.")]
        [Range(0.05f, 1f)] public float thickness;
        [Tooltip("Linear Gradient. The direction it brightens toward, in degrees: 0 is right, 90 is up.")]
        [Range(0f, 360f)] public float angle;
        [Tooltip("Cuts the bottom of the shape flat, like a cloud base. 1 cuts it at the middle.")]
        [Range(0f, 1f)] public float flattenBottom;
        [Tooltip("Width of the soft fade at the shape's edge. 0 is a hard edge.")]
        [Range(0f, 0.5f)] public float edgeSoftness;
        [Tooltip("How far the edge noise pushes the surface in and out.")]
        [Range(0f, 1f)] public float edgeNoiseStrength;
        [Tooltip("2D only. Uniform: edge noise is the same in every direction, for lobes. Radial: it is stretched outward " +
                 "from the centre, for spikes and splatter streaks; its Frequency becomes the number of spikes around the shape.")]
        public EdgeNoiseMode edgeNoiseMode;
        [Tooltip("Radial edge noise only. How many times longer the spikes are than they are wide.")]
        [Range(1f, 16f)] public float radialStretch;
        [Tooltip("The noise that breaks up the shape's edge. Its Remap shapes the bumps too.")]
        public NoiseLayer edgeNoise;

        public static NoiseShape Create(int seed) => new NoiseShape
        {
            type = ShapeType.None,
            type2D = Shape2DType.None,
            blendMode = NoiseBlendMode.Multiply,
            opacity = 1f,
            size = new Vector3(0.7f, 0.5f, 0.7f),
            size2D = new Vector2(0.7f, 0.7f),
            roundness = 0.3f,
            thickness = 0.4f,
            angle = 90f,
            flattenBottom = 0f,
            edgeSoftness = 0.1f,
            edgeNoiseStrength = 0.3f,
            edgeNoiseMode = EdgeNoiseMode.Uniform,
            radialStretch = 4f,
            edgeNoise = NoiseLayer.Create(NoiseType.Perlin, 3, 4, seed),
        };
    }

    /// <summary>
    /// 2D (not flipbook) only. Turns a channel into a signed distance field of its thresholded noise:
    /// 0.5 on the edge, brighter inside, darker outside. The field wraps, so it tiles like the noise.
    /// </summary>
    [Serializable]
    public struct NoiseDistanceField
    {
        [Tooltip("Replace this channel with a signed distance field of its noise, thresholded into inside and outside.")]
        public bool generate;
        [Tooltip("Noise at or above this value counts as inside the shape.")]
        [Range(0f, 1f)] public float threshold;
        [Tooltip("How far the field reaches from the edge before it clips to black or white, as a fraction of the texture width. " +
                 "0.0625 is 16 pixels on a 256 texture.")]
        [Range(0.002f, 0.5f)] public float spread;
        [Tooltip("Post-process the field into a lumpy, liquid look: smoothed creases, noisy wobble, then soft terraces.")]
        public bool liquidFilter;
        [Tooltip("Liquid Filter. Blurs the field to round off the sharp creases down its middle, as a fraction of the spread.")]
        [Range(0f, 1f)] public float smoothing;
        [Tooltip("Liquid Filter. How far noise pushes the field's values up and down, making blobby lumps and wobbly edges.")]
        [Range(0f, 0.5f)] public float wobble;
        [Tooltip("Liquid Filter. Size of the wobble lumps: how many times the noise repeats across the texture.")]
        [Range(1, 64)] public int wobbleFrequency;
        [Tooltip("Liquid Filter. Seed for the wobble noise.")]
        public int wobbleSeed;
        [Tooltip("Liquid Filter. Number of brightness steps on each side of the 0.5 edge, inside and out. The edge stays where it was. 0 leaves it smooth.")]
        [Range(0, 16)] public int terraces;
        [Tooltip("Liquid Filter. 0 gives hard steps between terraces; 0.5 blends them into gentle rolls.")]
        [Range(0f, 0.5f)] public float terraceSoftness;

        public static NoiseDistanceField Create() => new NoiseDistanceField
        {
            generate = false,
            threshold = 0.5f,
            spread = 0.0625f,
            liquidFilter = false,
            smoothing = 0.4f,
            wobble = 0.12f,
            wobbleFrequency = 14,
            wobbleSeed = 7,
            terraces = 5,
            terraceSoftness = 0.3f,
        };
    }

    /// <summary>Which way up a normal map's green channel points.</summary>
    public enum NormalFormat
    {
        [InspectorName("OpenGL (Y+, Unity)")] OpenGL,
        [InspectorName("DirectX (Y-)")] DirectX,
    }

    /// <summary>The channel an RGBA texture's normal map is built from.</summary>
    public enum HeightChannel { Red, Green, Blue, Alpha }

    /// How a Blend node combines its Layer with its Base, as in a paint program. New modes go at the end so saved
    /// everything stacked below it (layers only; on a shape it has no effect). New modes go at the end so saved assets keep theirs.
    /// </summary>
    public enum NoiseBlendMode { Normal, Add, Subtract, Multiply, Screen, Overlay, SoftLight, Darken, Lighten, Difference }

    public enum TextureSize
    {
        [InspectorName("16")] _16 = 16,
        [InspectorName("32")] _32 = 32,
        [InspectorName("64")] _64 = 64,
        [InspectorName("128")] _128 = 128,
        [InspectorName("256")] _256 = 256,
        [InspectorName("512")] _512 = 512,
        [InspectorName("1024")] _1024 = 1024,
        [InspectorName("2048")] _2048 = 2048,
    }

    /// <summary>One noise signal, one layer of a channel. Every octave tiles seamlessly on every axis.</summary>
    [Serializable]
    public struct NoiseLayer
    {
        [Tooltip("Layers 2-4 only. How this layer combines with the result of the layers before it. " +
                 "Warp doesn't add to the image: it pushes the layers below around, like a heat-haze distortion.")]
        public NoiseBlendMode blendMode;
        [Tooltip("Layers 2-4 only. 0 leaves the layers below unchanged, 1 applies the blend fully.")]
        [Range(0f, 1f)] public float opacity;
        [Tooltip("Warp only. How far the layers below are pushed, as a fraction of the texture: 0.1 moves them up to a tenth of its width. " +
                 "3D volumes are pushed through their depth too, by the same distance.")]
        [Range(0f, 0.5f)] public float warpStrength;
        [Tooltip("Perlin: smooth gradient noise. Value: blockier lattice noise. Worley: cellular. " +
                 "Perlin-Worley: Perlin eroded by inverted Worley, the usual base shape for volumetric clouds. " +
                 "Simplex: like Perlin but rounder, with less of a square grid showing through. " +
                 "Warped: Perlin pushed around by more of itself, for marbled, swirling smoke.")]
        public NoiseType type;
        [Tooltip("How many times the base pattern repeats across the texture. Whole numbers keep it tileable.")]
        [Min(1)] public int frequency;
        [Range(1, 8)] public int octaves;
        [Tooltip("FBM: plain sum of octaves. Ridged: sharp creases. Billow: puffy, rounded shapes.")]
        public FractalType fractal;
        [Tooltip("Frequency multiplier per octave. Rounded per octave so every octave still tiles.")]
        [Range(1f, 4f)] public float lacunarity;
        [Tooltip("Amplitude multiplier per octave (persistence).")]
        [Range(0f, 1f)] public float gain;
        [Tooltip("Worley only. F1: distance to the nearest point. F2: to the second nearest. F2 - F1: cell edges. " +
                 "Cell ID: a flat random shade per cell, for cracked or tiled breakups.")]
        public WorleyMode worleyMode;
        [Tooltip("Worley only. How far feature points stray from a regular grid.")]
        [Range(0f, 1f)] public float jitter;
        [Tooltip("Warped only. How far the noise is pushed around by its own inner noise, in cells of the base pattern. " +
                 "0 is plain Perlin; higher swirls it into marbled, smoky streaks.")]
        [Range(0f, 4f)] public float warpAmount;
        [Tooltip("2D flipbook only. How many times this noise slides across the texture over the whole flipbook, in X and Y. " +
                 "Whole numbers loop seamlessly; fractions leave a jump where the last frame wraps to the first. Negative scrolls left or down.")]
        public Vector2 scroll;
        [Tooltip("2D flipbook only. How much this noise changes in place over the loop, churning like smoke or fire instead of sliding. " +
                 "0 is still; negative runs it backwards. Fine octaves change faster than the base shape. Whole numbers loop seamlessly " +
                 "when every octave's frequency is a whole multiple of the base (Lacunarity 2, say); fractions leave a jump where the last " +
                 "frame wraps to the first, for Loop Crossfade to hide.")]
        public float evolve;
        public int seed;
        [Tooltip("Flip the result (1 - value). Inverted Worley F1 gives soft puffs.")]
        public bool invert;
        [Tooltip("2D only. Lay the noise out around the centre instead of across the texture, stretched outward into streaks. " +
                 "Ridged noise gives thin radiating strands; Worley gives trails of droplets. Frequency sets how many fit around a turn.")]
        public bool radialLayout;
        [Tooltip("Radial Layout only. How far each feature is pulled outward. Higher gives longer, straighter streaks.")]
        [Range(1f, 32f)] public float radialStretch;
        [Tooltip("Fade this noise toward black away from the centre of the texture, for detail that clusters around a shape.")]
        public bool radialFalloff;
        [Tooltip("Radial Falloff only. Distance from the centre where the fade starts. 1 reaches the middle of each side.")]
        [Range(0f, 1.5f)] public float falloffInner;
        [Tooltip("Radial Falloff only. Distance from the centre where the noise has faded to black. 1.41 reaches the corners.")]
        [Range(0f, 2f)] public float falloffOuter;
        [Tooltip("The values that become black (Min) and white (Max), after the Radial Falloff; everything between is stretched " +
                 "to fill 0-1. Narrow it to add contrast, set Min and Max equal for a hard threshold, or widen it past 0-1 to flatten " +
                 "toward grey. With a falloff, a higher Min thins the noise out toward the edges instead of just dimming it.")]
        [FormerlySerializedAs("range")] public Vector2 remap;
        [Tooltip("Ease the range with a smoothstep so values roll softly into black and white instead of clipping with a crease. " +
                 "Off gives a plain linear remap.")]
        public bool smoothRange;

        public static NoiseLayer Create(NoiseType type, int frequency, int octaves, int seed, bool invert = false) => new NoiseLayer
        {
            blendMode = NoiseBlendMode.Multiply,
            opacity = 1f,
            warpStrength = 0.1f,
            type = type,
            frequency = frequency,
            octaves = octaves,
            fractal = FractalType.FBM,
            lacunarity = 2f,
            gain = 0.5f,
            worleyMode = WorleyMode.F1,
            jitter = 1f,
            warpAmount = 1f,
            seed = seed,
            invert = invert,
            remap = new Vector2(0f, 1f),
            smoothRange = false,
            radialLayout = false,
            radialStretch = 6f,
            radialFalloff = false,
            falloffInner = 0.3f,
            falloffOuter = 1f,
        };
    }
}
