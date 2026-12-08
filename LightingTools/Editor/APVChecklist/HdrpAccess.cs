#if HDRP
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using Object = UnityEngine.Object;

namespace UnityTools.Lighting.Editor.APVChecklist
{
    /// <summary>
    /// HDRP settings the checklist reads and writes (the pipeline-independent APV parts are in ApvAccess). Public APIs
    /// are used where they exist; everything else goes through guarded SerializedObject paths that return null/false
    /// when HDRP changes, so callers can fall back to opening the right settings page instead of failing silently.
    /// </summary>
    internal static class HdrpAccess
    {
        // ---------- HDRP assets ----------

        /// <summary>The default pipeline asset plus every quality level's override, without duplicates.</summary>
        public static List<HDRenderPipelineAsset> GetAllHdrpAssets()
        {
            var assets = new List<HDRenderPipelineAsset>();
            void Add(RenderPipelineAsset asset)
            {
                if (asset is HDRenderPipelineAsset hd && !assets.Contains(hd)) assets.Add(hd);
            }

            Add(GraphicsSettings.defaultRenderPipeline);
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                Add(QualitySettings.GetRenderPipelineAssetAt(i));
            }
            return assets;
        }

        public static void SetLightProbeSystemToApv(HDRenderPipelineAsset asset)
        {
            Undo.RecordObject(asset, "Use Adaptive Probe Volumes");
            RenderPipelineSettings settings = asset.currentPlatformRenderPipelineSettings;
            settings.lightProbeSystem = RenderPipelineSettings.LightProbeSystem.AdaptiveProbeVolumes;
            asset.currentPlatformRenderPipelineSettings = settings;
            EditorUtility.SetDirty(asset);
        }

        public static void SetShadowmaskSupport(HDRenderPipelineAsset asset, bool enabled)
        {
            Undo.RecordObject(asset, "Enable Shadowmask Support");
            RenderPipelineSettings settings = asset.currentPlatformRenderPipelineSettings;
            settings.supportShadowMask = enabled;
            asset.currentPlatformRenderPipelineSettings = settings;
            EditorUtility.SetDirty(asset);
        }

        // ---------- Default frame settings (internal in HDRP 17, read through the serialized asset) ----------

        public static Object GetGlobalSettingsAsset()
        {
            Object settings = GraphicsSettings.GetSettingsForRenderPipeline<HDRenderPipeline>();
            if (settings != null) return settings;

            string guid = AssetDatabase.FindAssets("t:HDRenderPipelineGlobalSettings").FirstOrDefault();
            return guid == null ? null : AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(guid));
        }

        /// <summary>
        /// Reads a default Camera frame setting. Returns null when the serialized layout couldn't be found
        /// (HDRP changed), so the caller can say so instead of reporting a wrong value.
        /// </summary>
        public static bool? GetDefaultCameraFrameSetting(FrameSettingsField field)
        {
            if (!TryFindCameraFrameSettingsBits(out SerializedObject so, out SerializedProperty data1, out SerializedProperty data2)) return null;
            int bit = (int)field;
            ulong value = bit < 64 ? data1.ulongValue : data2.ulongValue;
            so.Dispose();
            return (value & (1UL << (bit % 64))) != 0;
        }

        public static bool SetDefaultCameraFrameSetting(FrameSettingsField field, bool enabled)
        {
            if (!TryFindCameraFrameSettingsBits(out SerializedObject so, out SerializedProperty data1, out SerializedProperty data2)) return false;
            int bit = (int)field;
            SerializedProperty property = bit < 64 ? data1 : data2;
            ulong mask = 1UL << (bit % 64);
            property.ulongValue = enabled ? property.ulongValue | mask : property.ulongValue & ~mask;
            so.ApplyModifiedProperties(); // records Undo
            so.Dispose();
            return true;
        }

        private static bool TryFindCameraFrameSettingsBits(out SerializedObject so, out SerializedProperty data1, out SerializedProperty data2)
        {
            so = null;
            data1 = data2 = null;
            Object asset = GetGlobalSettingsAsset();
            if (asset == null) return false;

            so = new SerializedObject(asset);
            SerializedProperty iterator = so.GetIterator();
            while (iterator.Next(true))
            {
                string path = iterator.propertyPath;
                if (path.Contains("Obsolete")) continue;
                if (path.EndsWith("m_Camera.bitDatas.data1")) data1 = iterator.Copy();
                else if (path.EndsWith("m_Camera.bitDatas.data2")) data2 = iterator.Copy();
                if (data1 != null && data2 != null) return true;
            }

            so.Dispose();
            so = null;
            return false;
        }

        public static void OpenHdrpGraphicsSettings()
        {
            SettingsService.OpenProjectSettings("Project/Graphics/Pipeline Specific Settings/HDRP");
        }

        // ---------- Volumes ----------

        public static VolumeProfile GetDefaultVolumeProfile()
        {
            try
            {
                return GraphicsSettings.GetRenderPipelineSettings<HDRPDefaultVolumeProfileSettings>()?.volumeProfile;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
#endif
