using System;
using Unity.Collections;
using Unity.GraphToolkit.Editor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    // Nodes for what happens around the noise itself: shapes, radial layouts and falloffs,
    // remaps and distance fields. In a graph each is a step that can go anywhere, any number of times.

    [Node("Generators", null, "Shape")]
    [Serializable]
    internal class ShapeNode : NoiseGraphNode
    {
        const string TypeOption = "Type";
        const string EdgeNoisePort = "Edge Noise";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, TypeOption, Shape2DType.Circle,
                "A mask: white inside the shape, black outside. Gradients are soft ramps with no hard edge. None is all white.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            Shape2DType type = Option(TypeOption, Shape2DType.Circle);
            bool gradient = type == Shape2DType.LinearGradient || type == Shape2DType.RadialGradient;
            AddCoordinatesInput(context);
            AddFieldInput(context, EdgeNoisePort, "Breaks up the edge: bright pushes it out, dark pulls it in. For spikes, give the noise Polar Coordinates.");
            AddSetting(context, "Edge Noise Strength", 0.3f, "How far the edge noise pushes the edge in and out.");
            if (type != Shape2DType.LinearGradient)
                AddSetting(context, "Size", new Vector2(0.7f, 0.7f), "Half-width and half-height, as a fraction of the texture. 1 touches its sides. Ring: the outer radius.");
            if (type == Shape2DType.Box)
                AddSetting(context, "Roundness", 0.3f, "Rounds the corners, 0 to 1.");
            if (type == Shape2DType.Ring)
                AddSetting(context, "Thickness", 0.4f, "Thickness of the ring, as a fraction of its radius.");
            if (type == Shape2DType.LinearGradient)
                AddSetting(context, "Angle", 90f, "The direction it brightens toward, in degrees: 0 is right, 90 is up.");
            if (!gradient)
            {
                AddSetting(context, "Edge Softness", 0.1f, "Width of the soft fade at the edge. 0 is a hard edge.");
                AddSetting(context, "Flatten Bottom", 0f, "Cuts the bottom of the shape flat. 1 cuts it at the middle.");
            }
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            Shape2DType type = Option(TypeOption, Shape2DType.Circle);
            if (type == Shape2DType.None)
            {
                e.SetField(this, OutPort, e.Constant(1f));
                return;
            }
            NoiseShape shape = NoiseShape.Create(0);
            shape.type2D = type;
            shape.size2D = Vector2.Max(Setting("Size", new Vector2(0.7f, 0.7f)), Vector2.one * 0.01f);
            shape.roundness = Mathf.Clamp01(Setting("Roundness", 0.3f));
            shape.thickness = Mathf.Clamp(Setting("Thickness", 0.4f), 0.05f, 1f);
            shape.angle = Setting("Angle", 90f);
            shape.flattenBottom = Mathf.Clamp01(Setting("Flatten Bottom", 0f));
            shape.edgeSoftness = Mathf.Clamp(Setting("Edge Softness", 0.1f), 0f, 0.5f);
            shape.edgeNoiseStrength = Mathf.Max(0f, Setting("Edge Noise Strength", 0.3f));
            e.SetField(this, OutPort, e.Shape(shape, e.CoordinatesInput(this, CoordinatesPort), e.FieldInput(this, EdgeNoisePort, 0.5f)));
        }
    }

    [Node("Generators", null, "Shape 3D")]
    [Serializable]
    internal class Shape3DNode : NoiseGraphNode
    {
        const string TypeOption = "Type";
        const string EdgeNoisePort = "Edge Noise";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, TypeOption, ShapeType.Sphere,
                "A volume mask for 3D noise, such as a cloud's base shape: white inside, black outside. None is all white. " +
                             "In a 2D texture it shows the slice through its middle.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            ShapeType type = Option(TypeOption, ShapeType.Sphere);
            AddCoordinatesInput(context);
            AddFieldInput(context, EdgeNoisePort, "Breaks up the surface: bright pushes it out, dark pulls it in.");
            AddSetting(context, "Edge Noise Strength", 0.3f, "How far the edge noise pushes the surface in and out.");
            AddSetting(context, "Size", new Vector3(0.7f, 0.5f, 0.7f), "Half-size on each axis, as a fraction of the volume. 1 touches its sides. Torus: X/Z is the outer radius of the ring.");
            if (type == ShapeType.Box || type == ShapeType.Cylinder)
                AddSetting(context, "Roundness", 0.3f, "Rounds the edges and corners, 0 to 1.");
            if (type == ShapeType.Torus)
                AddSetting(context, "Thickness", 0.4f, "Thickness of the ring, as a fraction of its radius.");
            AddSetting(context, "Edge Softness", 0.1f, "Width of the soft fade at the surface. 0 is a hard edge.");
            AddSetting(context, "Flatten Bottom", 0f, "Cuts the bottom of the shape flat, like a cloud base. 1 cuts it at the middle.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            ShapeType type = Option(TypeOption, ShapeType.Sphere);
            if (type == ShapeType.None)
            {
                e.SetField(this, OutPort, e.Constant(1f));
                return;
            }
            NoiseShape shape = NoiseShape.Create(0);
            shape.type = type;
            shape.size = Vector3.Max(Setting("Size", new Vector3(0.7f, 0.5f, 0.7f)), Vector3.one * 0.01f);
            shape.roundness = Mathf.Clamp01(Setting("Roundness", 0.3f, e));
            shape.thickness = Mathf.Clamp(Setting("Thickness", 0.4f, e), 0.05f, 1f);
            shape.flattenBottom = Mathf.Clamp01(Setting("Flatten Bottom", 0f, e));
            shape.edgeSoftness = Mathf.Clamp(Setting("Edge Softness", 0.1f, e), 0f, 0.5f);
            shape.edgeNoiseStrength = Mathf.Max(0f, Setting("Edge Noise Strength", 0.3f, e));
            e.SetField(this, OutPort, e.Shape(shape, e.CoordinatesInput(this, CoordinatesPort), e.FieldInput(this, EdgeNoisePort, 0.5f)));
        }
    }

    [Node("Generators", null, "Radial Falloff")]
    [Serializable]
    internal class RadialFalloffNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddCoordinatesInput(context);
            AddSetting(context, "Inner", 0.3f, "Distance from the centre where the fade starts. 1 reaches the middle of each side.");
            AddSetting(context, "Outer", 1f, "Distance from the centre where it has faded to black. 1.41 reaches the corners.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
            => e.SetField(this, OutPort, e.Falloff(e.CoordinatesInput(this, CoordinatesPort), Mathf.Max(0f, Setting("Inner", 0.3f)), Mathf.Max(0f, Setting("Outer", 1f))));
    }

    [Node("Coordinates", null, "Polar Coordinates")]
    [Serializable]
    internal class PolarCoordinatesNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddCoordinatesInput(context);
            AddSetting(context, "Stretch", 6f, "How far each feature is pulled outward. Higher gives longer, straighter streaks.");
            context.AddOutputPort<NoiseCoordinates>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
            => e.SetCoordinates(this, OutPort, e.Polar(e.CoordinatesInput(this, CoordinatesPort), Mathf.Max(1f, Setting("Stretch", 6f))));
    }

    [Node("Adjust", null, "Remap")]
    [Serializable]
    internal class RemapNode : NoiseGraphNode
    {
        const string ModeOption = "Mode";

        /// <summary>A curve that leaves the image as MinMax would without Smooth Range.</summary>
        static AnimationCurve StraightLine => AnimationCurve.Linear(0f, 0f, 1f, 1f);

        bool CurveMode => Option(ModeOption, NoiseRemapMode.MinMax) == NoiseRemapMode.Curve;

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, ModeOption, NoiseRemapMode.MinMax,
                "MinMax: a straight stretch from Min to Max, optionally eased. Curve: the stretched value is looked up on a curve, " +
                "for any shape of contrast, terracing or banding.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            bool curve = CurveMode;
            AddFieldInput(context, InPort);
            AddSetting(context, "Min", 0f, curve
                ? "The value that lands on the curve's left end (time 0). Above Max reverses the curve."
                : "The value that becomes black. Above Max inverts the image.");
            AddSetting(context, "Max", 1f, curve
                ? "The value that lands on the curve's right end (time 1). Equal to Min jumps from one end to the other."
                : "The value that becomes white. Equal to Min gives a hard threshold.");
            if (curve)
                AddSetting(context, "Curve", StraightLine, "The output for each point between Min (time 0) and Max (time 1). Values before Min and past Max " +
                                                          "use the curve's ends. Keys above 1 or below 0 go past white or black; a later Clamp brings them back.");
            else
                AddSetting(context, "Smooth Range", false, "Ease the range with a smoothstep.");
            AddSetting(context, "Dissolve", 0f, "Erodes the image away through its dark areas: 0 is as set up, 1 fully black, -1 fully white. Wire a Curve Over Cycle in to animate it.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            Vector2 range = NoiseGraphEvaluator.Dissolve(new Vector2(Setting("Min", 0f, e), Setting("Max", 1f, e)), Mathf.Clamp(Setting("Dissolve", 0f, e), -1f, 1f));
            NativeArray<float> input = e.FieldInput(this, InPort, 0f);
            e.SetField(this, OutPort, CurveMode
                ? e.CurveRemap(input, range, Setting<AnimationCurve>("Curve", null) ?? StraightLine)
                : e.Remap(input, range, Setting("Smooth Range", false)));
        }
    }

    [Node("Adjust", null, "Distance Field")]
    [Serializable]
    internal class DistanceFieldNode : NoiseGraphNode
    {
        const string LiquidOption = "Liquid Filter";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, LiquidOption, false,
                "Post-process the field into a lumpy, liquid look: smoothed creases, noisy wobble, then soft terraces.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort, "Thresholded into inside and outside; the result is 0.5 on the edge, brighter inside, darker outside.");
            AddSetting(context, "Threshold", 0.5f, "Values at or above this count as inside the shape.");
            AddSetting(context, "Spread", 0.0625f, "How far the field reaches from the edge before it clips, as a fraction of the texture's width.");
            if (Option(LiquidOption, false))
            {
                AddSetting(context, "Smoothing", 0.4f, "Blurs the field to round off its creases, as a fraction of the spread (0 to 1).");
                AddSetting(context, "Wobble", 0.12f, "How far noise pushes the field's values up and down (0 to 0.5).");
                AddSetting(context, "Wobble Frequency", 14, "How many times the wobble noise repeats across the texture.");
                AddSetting(context, "Wobble Seed", 7);
                AddSetting(context, "Terraces", 5, "Brightness steps on each side of the edge. 0 leaves it smooth.");
                AddSetting(context, "Terrace Softness", 0.3f, "0 gives hard steps; 0.5 blends them into gentle rolls.");
            }
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            NoiseDistanceField settings = NoiseDistanceField.Create();
            settings.generate = true;
            settings.threshold = Mathf.Clamp01(Setting("Threshold", 0.5f));
            settings.spread = Mathf.Clamp(Setting("Spread", 0.0625f), 0.002f, 0.5f);
            settings.liquidFilter = Option(LiquidOption, false);
            settings.smoothing = Mathf.Clamp01(Setting("Smoothing", 0.4f));
            settings.wobble = Mathf.Clamp(Setting("Wobble", 0.12f), 0f, 0.5f);
            settings.wobbleFrequency = Mathf.Clamp(Setting("Wobble Frequency", 14), 1, 64);
            // Each cell of a variation atlas gets its own wobble, like its noise.
            settings.wobbleSeed = Setting("Wobble Seed", 7) + e.Context.SeedOffset;
            if (e.Context.Is3D)
                e.Problems.Add("Distance Field works on one slice at a time, so in a 3D volume it measures distance within each slice, not through the depth.");
            settings.terraces = Mathf.Clamp(Setting("Terraces", 5), 0, 16);
            settings.terraceSoftness = Mathf.Clamp(Setting("Terrace Softness", 0.3f), 0f, 0.5f);
            e.SetField(this, OutPort, e.SignedDistance(e.FieldInput(this, InPort, 0f), settings));
        }
    }
}
