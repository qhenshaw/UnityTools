using System;
using Unity.GraphToolkit.Editor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    // Arithmetic on images and on the per-frame numbers that drive settings, a blur, and the normal and flow maps as
    // nodes, so their results can be used inside the graph and not only exported.

    [Node("Maths", null, "Math")]
    [Serializable]
    internal class MathNode : NoiseGraphNode
    {
        const string OperationOption = "Operation";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, OperationOption, NoiseMathOperation.Add,
                "What to do with A and B at each pixel. Power raises A to B. Difference is how far apart they are.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, "A", "The first image. Unwired is black.");
            AddFieldInput(context, "B", "The second image. Unwired uses B Value everywhere.");
            AddSetting(context, "B Value", 1f, "Used for B when nothing is wired into it, e.g. to multiply an image by 2.");
            AddSetting(context, "Clamp", false, "Limit the result to 0-1. Off lets values run past black and white for later nodes to bring back.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
            => e.SetField(this, OutPort, e.Math(e.FieldInput(this, "A", 0f), e.FieldInput(this, "B", Setting("B Value", 1f, e)),
                Option(OperationOption, NoiseMathOperation.Add), Setting("Clamp", false)));
    }

    [Node("Maths", null, "Invert")]
    [Serializable]
    internal class InvertNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort, "Black becomes white and white becomes black.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
            => e.SetField(this, OutPort, e.Linear(e.FieldInput(this, InPort, 0f), -1f, 1f, float.MinValue, float.MaxValue));
    }

    [Node("Maths", null, "Clamp")]
    [Serializable]
    internal class ClampNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort);
            AddSetting(context, "Min", 0f, "Values below this become this.");
            AddSetting(context, "Max", 1f, "Values above this become this.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            float min = Setting("Min", 0f, e), max = Setting("Max", 1f, e);
            e.SetField(this, OutPort, e.Linear(e.FieldInput(this, InPort, 0f), 1f, 0f, Mathf.Min(min, max), Mathf.Max(min, max)));
        }
    }

    [Node("Adjust", null, "Blur")]
    [Serializable]
    internal class BlurNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort, "Blurred with a soft, round falloff that wraps round the edges, so a tileable image stays tileable.");
            AddSetting(context, "Radius", 0.02f, "How far the blur reaches, as a fraction of the texture's width. 0 leaves the image as it is.");
            context.AddOutputPort<NoiseField>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            if (e.Context.Is3D)
                e.Problems.Add("Blur works on one slice at a time, so in a 3D volume it blurs within each slice, not through the depth.");
            e.SetField(this, OutPort, e.Blur(e.FieldInput(this, InPort, 0f), Mathf.Clamp(Setting("Radius", 0.02f, e), 0f, 1f) * e.Size));
        }
    }

    [Node("Adjust", null, "Normal Map")]
    [Serializable]
    internal class NormalMapNode : NoiseGraphNode
    {
        const string FormatOption = "Format";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, FormatOption, NormalFormat.OpenGL,
                "Unity and OpenGL tools expect green (Y) up; DirectX tools such as Unreal expect it down.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort, "The height: white is high, black is low.");
            AddSetting(context, "Strength", 4f, "How tall the bumps are: the height of white above black, in hundredths of the texture's width (0 to 10).");
            AddSetting(context, "Flip Height", false, "Invert the height, so dark is high and bright is low: bumps become dents.");
            context.AddOutputPort<NoiseField>("X").WithTooltip("The normal's X, packed into 0-1 as a normal map's red channel.").Build();
            context.AddOutputPort<NoiseField>("Y").WithTooltip("The normal's Y, packed into 0-1 as a normal map's green channel.").Build();
            context.AddOutputPort<NoiseField>("Z").WithTooltip("The normal's Z, packed into 0-1 as a normal map's blue channel.").Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            if (e.Context.Is3D)
                e.Problems.Add("Normal Map works on one slice at a time, so in a 3D volume it gives each slice's own 2D normals.");
            float height = Mathf.Max(Setting("Strength", 4f, e), 0f) * 0.01f * (Setting("Flip Height", false) ? -1f : 1f);
            var normals = e.Normals(e.FieldInput(this, InPort, 0f), height, Option(FormatOption, NormalFormat.OpenGL) == NormalFormat.DirectX);
            e.SetField(this, "X", normals.x);
            e.SetField(this, "Y", normals.y);
            e.SetField(this, "Z", normals.z);
        }
    }

    [Node("Adjust", null, "Flow Map")]
    [Serializable]
    internal class FlowMapNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddFieldInput(context, InPort, "Flow swirls around this image's bright and dark spots, following its contours.");
            AddSetting(context, "Reverse", false, "Flip the flow's direction. Off, it runs anticlockwise round bright spots.");
            context.AddOutputPort<NoiseField>("X").WithTooltip("Flow to the right, packed into 0-1: 0.5 is still.").Build();
            context.AddOutputPort<NoiseField>("Y").WithTooltip("Flow upward, packed into 0-1: 0.5 is still.").Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
        {
            if (e.Context.Is3D)
                e.Problems.Add("Flow Map works on one slice at a time, so in a 3D volume it gives each slice's own 2D flow. For 3D flow use the Output's Bake Flow Map.");
            var flow = e.Flow(e.FieldInput(this, InPort, 0f), Setting("Reverse", false));
            e.SetField(this, "X", flow.x);
            e.SetField(this, "Y", flow.y);
        }
    }

    [Node("Animation", null, "Number Math")]
    [Serializable]
    internal class NumberMathNode : ScalarNode
    {
        const string OperationOption = "Operation";

        protected override void OnDefineOptions(IOptionDefinitionContext context)
        {
            AddOption(context, OperationOption, NoiseMathOperation.Multiply,
                "What to do with A and B. Wire Curve Over Cycle or Cycle Time nodes in to combine or scale them.");
        }

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddSetting(context, "A", 1f);
            AddSetting(context, "B", 1f);
            context.AddOutputPort<float>(OutPort).Build();
        }

        internal override float Value(NoiseGraphEvaluator e)
            => NoiseGraphEvaluator.Apply(Option(OperationOption, NoiseMathOperation.Multiply), Setting("A", 1f, e), Setting("B", 1f, e));
    }
}
