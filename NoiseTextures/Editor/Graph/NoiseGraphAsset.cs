using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>
    /// What a .noisegraph file imports as. It holds nothing (the graph itself is read from the file by Graph Toolkit)
    /// and is only there to give noise graphs their icon.
    /// </summary>
    [Icon(IconPath)]
    internal class NoiseGraphAsset : ScriptableObject
    {
        internal const string IconPath = "Packages/com.qhenshaw.unitytools/NoiseTextures/Editor/Icons/NoiseGraph.png";
    }
}
