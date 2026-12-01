using System;
using Unity.GraphToolkit.Editor;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    // Nodes that make a flipbook move. Outside a flipbook time stands still at 0, so they leave the image as it is.

    [Node("Coordinates", null, "Scroll")]
    [Serializable]
    internal class ScrollNode : NoiseGraphNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddCoordinatesInput(context);
            AddSetting(context, "Amount", new Vector2(1f, 0f), "Flipbook only. How many times the image slides across the texture over the whole loop, in X and Y. " +
                                                                 "Whole numbers loop seamlessly; negative scrolls left or down.");
            context.AddOutputPort<NoiseCoordinates>(OutPort).Build();
        }

        internal override void Evaluate(NoiseGraphEvaluator e)
            => e.SetCoordinates(this, OutPort, e.Scroll(e.CoordinatesInput(this, CoordinatesPort), Setting("Amount", new Vector2(1f, 0f))));
    }

    [Node("Animation", null, "Curve Over Cycle")]
    [Serializable]
    internal class CurveOverCycleNode : ScalarNode
    {
        static AnimationCurve DefaultCurve => new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.5f, 1f), new Keyframe(1f, 0f));

        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddSetting(context, "Curve", DefaultCurve, "A number over the flipbook's loop: 0 is the first frame, 1 the end of the loop, where it wraps back to the first. " +
                                                       "Wire Out into any number setting, such as a Blend's Opacity, a Noise's Dissolve or the Output's Brightness.");
            context.AddOutputPort<float>(OutPort).Build();
        }

        internal override float Value(NoiseGraphEvaluator e)
        {
            AnimationCurve curve = Setting<AnimationCurve>("Curve", null);
            return curve != null ? curve.Evaluate(e.Context.CurveTime) : 0f;
        }
    }

    [Node("Animation", null, "Cycle Time")]
    [Serializable]
    internal class CycleTimeNode : ScalarNode
    {
        protected override void OnDefinePorts(IPortDefinitionContext context)
        {
            AddSetting(context, "From", 0f, "The value at the first frame.");
            AddSetting(context, "To", 1f, "The value at the end of the loop.");
            context.AddOutputPort<float>(OutPort).Build();
        }

        internal override float Value(NoiseGraphEvaluator e)
            => Mathf.LerpUnclamped(Setting("From", 0f), Setting("To", 1f), e.Context.CurveTime);
    }
}
