#if URP
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityTools.Lighting.Editor.APVChecklist
{
    /// <summary>
    /// URP settings the checklist reads and writes (the pipeline-independent APV parts are in ApvAccess). URP keeps
    /// the light probe system and mixed lighting switches' setters internal, so they're written through the
    /// serialized asset, which also records Undo.
    /// </summary>
    internal static class UrpAccess
    {
        // ---------- URP assets ----------

        /// <summary>The default pipeline asset plus every quality level's override, without duplicates.</summary>
        public static List<UniversalRenderPipelineAsset> GetAllUrpAssets()
        {
            var assets = new List<UniversalRenderPipelineAsset>();
            void Add(RenderPipelineAsset asset)
            {
                if (asset is UniversalRenderPipelineAsset urp && !assets.Contains(urp)) assets.Add(urp);
            }

            Add(GraphicsSettings.defaultRenderPipeline);
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                Add(QualitySettings.GetRenderPipelineAssetAt(i));
            }
            return assets;
        }

        public static bool UsesApv(UniversalRenderPipelineAsset asset) => asset.lightProbeSystem == LightProbeSystem.ProbeVolumes;

        public static bool SetLightProbeSystemToApv(UniversalRenderPipelineAsset asset)
        {
            return SetSerialized(asset, "m_LightProbeSystem", p => p.intValue = (int)LightProbeSystem.ProbeVolumes);
        }

        public static bool SetMixedLightingSupport(UniversalRenderPipelineAsset asset, bool enabled)
        {
            return SetSerialized(asset, "m_MixedLightingSupported", p => p.boolValue = enabled);
        }

        private static bool SetSerialized(UniversalRenderPipelineAsset asset, string propertyName, Action<SerializedProperty> set)
        {
            using (var so = new SerializedObject(asset))
            {
                SerializedProperty property = so.FindProperty(propertyName);
                if (property == null)
                {
                    Debug.LogWarning($"APV Bake Checklist: couldn't find {propertyName} on '{asset.name}'; opening URP Graphics settings instead.", asset);
                    Selection.activeObject = asset;
                    return false;
                }
                set(property);
                so.ApplyModifiedProperties();
            }
            EditorUtility.SetDirty(asset);
            return true;
        }

        public static void OpenUrpGraphicsSettings()
        {
            SettingsService.OpenProjectSettings("Project/Graphics/Pipeline Specific Settings/URP");
        }

        // ---------- Volumes ----------

        public static VolumeProfile GetDefaultVolumeProfile()
        {
            try
            {
                return GraphicsSettings.GetRenderPipelineSettings<URPDefaultVolumeProfileSettings>()?.volumeProfile;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
#endif
