#if HDRP || URP
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace UnityTools.Lighting.Editor.APVChecklist
{
    internal enum ApvPipeline
    {
        None,
        Hdrp,
        Urp,
    }

    /// <summary>
    /// APV settings the checklist reads and writes that work the same in HDRP and URP: baking sets, the Lighting
    /// window's APV tab and volume overrides. Internal APIs go through guarded reflection that returns null/false
    /// when Unity changes, so callers can fall back to opening the right window instead of failing silently.
    /// </summary>
    internal static class ApvAccess
    {
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        // ---------- Pipeline ----------

        /// <summary>The render pipeline the project renders with now (both packages can be installed at once).</summary>
        public static ApvPipeline ActivePipeline
        {
            get
            {
                RenderPipelineAsset asset = GraphicsSettings.currentRenderPipeline;
#if HDRP
                if (asset is UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset) return ApvPipeline.Hdrp;
#endif
#if URP
                if (asset is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset) return ApvPipeline.Urp;
#endif
                return ApvPipeline.None;
            }
        }

        public static string PipelineName => ActivePipeline == ApvPipeline.Hdrp ? "HDRP" : ActivePipeline == ApvPipeline.Urp ? "URP" : "the render pipeline";

        /// <summary>The active pipeline's default volume profile (Project Settings > Graphics), or null.</summary>
        public static VolumeProfile GetDefaultVolumeProfile()
        {
            switch (ActivePipeline)
            {
#if HDRP
                case ApvPipeline.Hdrp: return HdrpAccess.GetDefaultVolumeProfile();
#endif
#if URP
                case ApvPipeline.Urp: return UrpAccess.GetDefaultVolumeProfile();
#endif
                default: return null;
            }
        }

        // ---------- Volumes ----------

        /// <summary>Adds an override to a profile asset, persisting the component as a sub-asset like the Volume inspector does.</summary>
        public static T AddOverride<T>(VolumeProfile profile) where T : VolumeComponent
        {
            Undo.RecordObject(profile, $"Add {typeof(T).Name}");
            T component = profile.Add<T>(true);
            if (EditorUtility.IsPersistent(profile))
            {
                AssetDatabase.AddObjectToAsset(component, profile);
                component.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            }
            Undo.RegisterCreatedObjectUndo(component, $"Add {typeof(T).Name}");
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            return component;
        }

        // ---------- Baking sets ----------

        public static List<ProbeVolumeBakingSet> FindAllBakingSets()
        {
            return AssetDatabase.FindAssets("t:ProbeVolumeBakingSet")
                .Select(guid => AssetDatabase.LoadAssetAtPath<ProbeVolumeBakingSet>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(set => set != null)
                .ToList();
        }

        /// <summary>
        /// The saved Baking Set asset that lists the scene. Uses APV's own scene-to-set lookup when it points at a saved
        /// asset that really lists the scene, and otherwise searches the assets' scene lists. Temporary sets made by
        /// the Lighting window's Single Scene mode are never returned: they aren't saved and vanish when it switches.
        /// </summary>
        public static ProbeVolumeBakingSet FindBakingSetForScene(IEnumerable<ProbeVolumeBakingSet> sets, string sceneGuid)
        {
            if (string.IsNullOrEmpty(sceneGuid)) return null;
            ProbeVolumeBakingSet registered = GetRegisteredBakingSet(sceneGuid);
            if (registered != null && !IsTemporary(registered) && registered.sceneGUIDs.Contains(sceneGuid)) return registered;
            return sets.FirstOrDefault(set => set.sceneGUIDs.Contains(sceneGuid));
        }

        /// <summary>
        /// The set APV's in-memory scene-to-set lookup maps the scene to. This is what TryAddScene checks, so it can
        /// differ from the saved assets (e.g. a temporary Single Scene set). Null when unmapped or Unity changed.
        /// </summary>
        public static ProbeVolumeBakingSet GetRegisteredBakingSet(string sceneGuid)
        {
            try
            {
                MethodInfo lookup = typeof(ProbeVolumeBakingSet).GetMethod("GetBakingSetForScene",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                return lookup?.Invoke(null, new object[] { sceneGuid }) as ProbeVolumeBakingSet;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>An unsaved set, like the one the Lighting window makes in Single Scene mode.</summary>
        public static bool IsTemporary(ProbeVolumeBakingSet set) => set != null && !EditorUtility.IsPersistent(set);

        /// <summary>
        /// If APV maps the scene to a temporary (unsaved) set, takes it out of that set so TryAddScene accepts it.
        /// Returns the saved set that still claims the scene, if any, so the caller can report it.
        /// </summary>
        public static ProbeVolumeBakingSet ReleaseFromTemporarySet(string sceneGuid)
        {
            ProbeVolumeBakingSet registered = GetRegisteredBakingSet(sceneGuid);
            if (registered == null) return null;
            if (!IsTemporary(registered)) return registered;
            registered.RemoveScene(sceneGuid);
            return null;
        }

        // ---------- Lighting window APV tab (internal ProbeVolumeLightingTab) ----------

        private static object GetLightingTab(out Type tabType)
        {
            tabType = typeof(AdaptiveProbeVolumes).Assembly.GetType("UnityEngine.Rendering.ProbeVolumeLightingTab");
            return tabType?.GetField("instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        }

        /// <summary>
        /// Whether the Lighting window's Adaptive Probe Volumes tab is in Single Scene baking mode. In that mode it
        /// keeps a temporary set for the active scene and takes that scene out of multi-scene sets. Null if unknown.
        /// </summary>
        public static bool? IsLightingTabInSingleSceneMode()
        {
            try
            {
                object tab = GetLightingTab(out Type tabType);
                if (tab == null) return null;
                return tabType.GetField("m_SingleSceneMode", AnyInstance)?.GetValue(tab) as bool?;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Makes the set active in the Lighting window and in APV, the way picking it in the Lighting window does.
        /// That drops the tab's temporary set and switches it to Baking Set mode (the set has singleSceneMode off).
        /// Returns false when Unity's internals changed; the caller then asks the user to pick the set by hand.
        /// </summary>
        public static bool MakeActiveBakingSet(ProbeVolumeBakingSet set)
        {
            try
            {
                Undo.RecordObject(set, "Use Baking Set");
                SetFieldIfPresent(set, "singleSceneMode", false);
                EditorUtility.SetDirty(set);

                object tab = GetLightingTab(out Type tabType);
                PropertyInfo activeSet = tabType?.GetProperty("activeSet", AnyInstance);
                if (tab == null || activeSet == null) return false;
                activeSet.SetValue(tab, set);
                tabType.GetField("m_SingleSceneMode", AnyInstance)?.SetValue(tab, false);

                MethodInfo setActive = typeof(ProbeReferenceVolume).GetMethod("SetActiveBakingSet", AnyInstance, null, new[] { typeof(ProbeVolumeBakingSet) }, null);
                if (setActive != null)
                {
                    typeof(ProbeReferenceVolume).GetMethod("Clear", AnyInstance, null, Type.EmptyTypes, null)?.Invoke(ProbeReferenceVolume.instance, null);
                    setActive.Invoke(ProbeReferenceVolume.instance, new object[] { set });
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"APV Bake Checklist: couldn't switch the Lighting window to '{set.name}' ({e.GetBaseException().Message}).");
                return false;
            }
        }

        /// <summary>Creates a baking set with Unity's defaults (SetDefaults is internal, so it's called by reflection).</summary>
        public static ProbeVolumeBakingSet CreateBakingSet(string assetPath)
        {
            var set = ScriptableObject.CreateInstance<ProbeVolumeBakingSet>();
            set.name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            InvokeIfPresent(set, "SetDefaults");
            SetFieldIfPresent(set, "singleSceneMode", false);
            AssetDatabase.CreateAsset(set, AssetDatabase.GenerateUniqueAssetPath(assetPath));
            Undo.RegisterCreatedObjectUndo(set, "Create Baking Set");
            return set;
        }

        /// <summary>Disk size of the set's baked data in bytes, or -1 when Unity's internal size methods aren't found.</summary>
        public static long GetBakedDataSize(ProbeVolumeBakingSet set)
        {
            try
            {
                Type type = typeof(ProbeVolumeBakingSet);
                MethodInfo shared = type.GetMethod("GetDiskSizeOfSharedData", AnyInstance);
                MethodInfo scenario = type.GetMethod("GetDiskSizeOfScenarioData", AnyInstance);
                if (shared == null || scenario == null) return -1;

                long total = (long)shared.Invoke(set, null);
                foreach (string name in set.lightingScenarios)
                {
                    total += (long)scenario.Invoke(set, new object[] { name });
                }
                return total;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        public static bool HasBakedData(ProbeVolumeBakingSet set)
        {
            return set.lightingScenarios.Any(set.HasBakedData);
        }

        // ---------- Windows ----------

        public static void OpenLightingWindow()
        {
            EditorApplication.ExecuteMenuItem("Window/Rendering/Lighting");
        }

        public static void OpenRenderingDebugger()
        {
            EditorApplication.ExecuteMenuItem("Window/Analysis/Rendering Debugger");
        }

        // ---------- reflection helpers ----------

        private static void InvokeIfPresent(object target, string method)
        {
            try
            {
                target.GetType().GetMethod(method, AnyInstance, null, Type.EmptyTypes, null)?.Invoke(target, null);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"APV Bake Checklist: couldn't call {target.GetType().Name}.{method} ({e.GetBaseException().Message}). Check the new asset in the Lighting window.");
            }
        }

        private static void SetFieldIfPresent(object target, string field, object value)
        {
            try
            {
                target.GetType().GetField(field, AnyInstance)?.SetValue(target, value);
            }
            catch (Exception)
            {
                // Optional setting; the Lighting window shows the real value.
            }
        }
    }
}
#endif
