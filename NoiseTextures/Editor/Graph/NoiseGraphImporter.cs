using UnityEditor.AssetImporters;
using UnityEngine;

namespace UnityTools.NoiseTextures.Graphs
{
    /// <summary>Imports a .noisegraph file as a <see cref="NoiseGraphAsset"/>, so it has the noise graph icon.</summary>
    [ScriptedImporter(1, NoiseGraph.AssetExtension)]
    internal class NoiseGraphImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            var asset = ScriptableObject.CreateInstance<NoiseGraphAsset>();
            ctx.AddObjectToAsset("NoiseGraph", asset);
            ctx.SetMainObject(asset);
        }
    }
}
