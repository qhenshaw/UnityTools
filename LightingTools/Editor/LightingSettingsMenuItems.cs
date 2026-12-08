using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

#if HDRP
using UnityEngine.Rendering.HighDefinition;
#endif

namespace UnityTools.Lighting.Editor
{
    /// <summary>
    /// HDRP: GameObject > Light > Assign Volume to Open Scenes. With a Volume selected, makes its profile the Static
    /// Lighting Sky of every loaded scene and copies its scene's Lighting Settings asset to them.
    /// URP: GameObject > Light > Assign Environment to Open Scenes. Copies the selected object's scene's (or the active
    /// scene's) environment (skybox, ambient and reflection sources, fog) and Lighting Settings asset to every loaded scene.
    /// </summary>
    public static class LightingSettingsMenuItems
    {
        internal static IEnumerable<Scene> GetLoadedScenes()
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded) yield return scene;
            }
        }

        /// <summary>Gives every loaded scene the source scene's Lighting Settings asset. Logs what it did.</summary>
        private static void CopyLightingSettings(Scene source)
        {
            LightingSettings activeLightingSettings = Lightmapping.GetLightingSettingsForScene(source);
            if (activeLightingSettings != null)
            {
                foreach (Scene scene in GetLoadedScenes())
                {
                    Lightmapping.SetLightingSettingsForScene(scene, activeLightingSettings);
                }
                Debug.Log($"Updated LightingSettings to: {activeLightingSettings.name}", activeLightingSettings);
            }
            else
            {
                Debug.LogWarning($"Scene '{source.name}' has no Lighting Settings asset, so Lighting Settings were not " +
                                 "copied to the other scenes. Assign one in Window > Rendering > Lighting.");
            }
        }

#if HDRP
        private const string AssignVolumeMenu = "GameObject/Light/Assign Volume to Open Scenes";
        internal const string StaticSkyObjectName = "Runtime-StaticLightingSky";

        [MenuItem(AssignVolumeMenu, true)]
        private static bool ValidateAssignSelectedVolume()
        {
            return Selection.activeGameObject != null && Selection.activeGameObject.GetComponent<Volume>() != null;
        }

        [MenuItem(AssignVolumeMenu, false, priority = -10)]
        private static void AssignSelectedVolume()
        {
            Volume volume = Selection.activeGameObject != null ? Selection.activeGameObject.GetComponent<Volume>() : null;
            if (volume == null || volume.sharedProfile == null)
            {
                Debug.LogError("Assign Volume: the selected GameObject needs a Volume component with a profile assigned.");
                return;
            }

            AssignVolumeToLoadedScenes(volume);
        }

        /// <summary>
        /// Uses the volume's profile as the Static Lighting Sky of every loaded scene, and copies the volume
        /// scene's LightingSettings asset to every loaded scene. Logs what it changed and what it skipped.
        /// </summary>
        internal static void AssignVolumeToLoadedScenes(Volume volume)
        {
            VolumeProfile profile = volume.sharedProfile;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Assign Volume to Open Scenes");

            foreach (Scene scene in GetLoadedScenes())
            {
                AssignEnvironmentProfile(scene, profile);
            }
            Debug.Log($"Updated HDRP Environment Profile to: {profile.name}", profile);

            CopyLightingSettings(volume.gameObject.scene);

            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkAllScenesDirty();
        }

        /// <summary>All StaticLightingSky components in a loaded scene, including hidden and inactive ones.</summary>
        internal static List<StaticLightingSky> FindStaticLightingSkies(Scene scene)
        {
            var result = new List<StaticLightingSky>();
            if (!scene.IsValid() || !scene.isLoaded) return result;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                result.AddRange(root.GetComponentsInChildren<StaticLightingSky>(true));
            }
            return result;
        }

        internal static void AssignEnvironmentProfile(Scene scene, VolumeProfile profile)
        {
            List<StaticLightingSky> skies = FindStaticLightingSkies(scene);
            StaticLightingSky staticSky = skies.Count > 0 ? skies[0] : null;
            if (skies.Count > 1)
            {
                Debug.LogWarning($"Scene '{scene.name}' has {skies.Count} Static Lighting Sky components; using the one on " +
                                 $"'{staticSky.gameObject.name}'. Use the APV Bake Checklist to remove the duplicates.", staticSky);
            }

            if (staticSky == null)
            {
                GameObject go = new GameObject(StaticSkyObjectName) { hideFlags = HideFlags.HideInHierarchy };
                SceneManager.MoveGameObjectToScene(go, scene);
                Undo.RegisterCreatedObjectUndo(go, "Create Static Lighting Sky");
                staticSky = go.AddComponent<StaticLightingSky>();
            }

            Undo.RecordObject(staticSky, "Change HDRP Environment Profile");
            staticSky.profile = profile;
            staticSky.staticLightingSkyUniqueID = ResolveSkyUniqueID(profile, staticSky.staticLightingSkyUniqueID);
            EditorUtility.SetDirty(staticSky);
        }

        /// <summary>
        /// The sky type the profile's Visual Environment selects. Without a Visual Environment, uses the first
        /// sky in the profile, and otherwise keeps the current ID, logging a warning instead of guessing.
        /// </summary>
        private static int ResolveSkyUniqueID(VolumeProfile profile, int currentID)
        {
            if (profile.TryGet(out VisualEnvironment ve)) return ve.skyType.value;

            foreach (VolumeComponent component in profile.components)
            {
                if (component is SkySettings sky)
                {
                    Debug.LogWarning($"Profile '{profile.name}' has no Visual Environment override; using its {sky.GetType().Name} as the static lighting sky.", profile);
                    return SkySettings.GetUniqueID(sky.GetType());
                }
            }

            Debug.LogWarning($"Profile '{profile.name}' has no Visual Environment or sky override, so the static lighting sky type was left unchanged.", profile);
            return currentID;
        }
#endif

#if URP
        private const string AssignEnvironmentMenu = "GameObject/Light/Assign Environment to Open Scenes";

        [MenuItem(AssignEnvironmentMenu, true)]
        private static bool ValidateAssignEnvironment()
        {
            return GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset &&
                   SceneManager.loadedSceneCount > 1;
        }

        [MenuItem(AssignEnvironmentMenu, false, priority = -10)]
        private static void AssignEnvironment()
        {
            Scene source = Selection.activeGameObject != null ? Selection.activeGameObject.scene : SceneManager.GetActiveScene();
            AssignEnvironmentToLoadedScenes(source);
        }

        /// <summary>
        /// Copies the source scene's environment (Lighting window > Environment, plus fog) and Lighting Settings asset to
        /// every loaded scene. Render settings belong to the active scene, so each scene is made active in turn.
        /// </summary>
        internal static void AssignEnvironmentToLoadedScenes(Scene source)
        {
            Scene active = SceneManager.GetActiveScene();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Assign Environment to Open Scenes");
            try
            {
                SceneManager.SetActiveScene(source);
                var environment = Environment.Capture();
                foreach (Scene scene in GetLoadedScenes())
                {
                    if (scene == source) continue;
                    SceneManager.SetActiveScene(scene);
                    Object renderSettings = GetRenderSettingsObject();
                    if (renderSettings != null) Undo.RecordObject(renderSettings, "Assign Environment");
                    environment.Apply();
                }
                Debug.Log($"Copied the environment of '{source.name}' (skybox '{(environment.Skybox != null ? environment.Skybox.name : "none")}') to the loaded scenes.");
                CopyLightingSettings(source);
            }
            finally
            {
                SceneManager.SetActiveScene(active);
            }
            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkAllScenesDirty();
        }

        /// <summary>The active scene's RenderSettings object, for Undo (RenderSettings.GetRenderSettings is internal).</summary>
        private static Object GetRenderSettingsObject()
        {
            try
            {
                return typeof(RenderSettings).GetMethod("GetRenderSettings",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                    ?.Invoke(null, null) as Object;
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        /// <summary>The environment part of the active scene's RenderSettings.</summary>
        private struct Environment
        {
            public Material Skybox;
            private AmbientMode _ambientMode;
            private Color _ambientSky, _ambientEquator, _ambientGround, _ambientLight;
            private float _ambientIntensity;
            private DefaultReflectionMode _reflectionMode;
            private Texture _customReflection;
            private float _reflectionIntensity;
            private int _reflectionBounces, _reflectionResolution;
            private Color _subtractiveShadowColor;
            private bool _fog;
            private FogMode _fogMode;
            private Color _fogColor;
            private float _fogDensity, _fogStart, _fogEnd;

            public static Environment Capture()
            {
                return new Environment
                {
                    Skybox = RenderSettings.skybox,
                    _ambientMode = RenderSettings.ambientMode,
                    _ambientSky = RenderSettings.ambientSkyColor,
                    _ambientEquator = RenderSettings.ambientEquatorColor,
                    _ambientGround = RenderSettings.ambientGroundColor,
                    _ambientLight = RenderSettings.ambientLight,
                    _ambientIntensity = RenderSettings.ambientIntensity,
                    _reflectionMode = RenderSettings.defaultReflectionMode,
                    _customReflection = RenderSettings.customReflectionTexture,
                    _reflectionIntensity = RenderSettings.reflectionIntensity,
                    _reflectionBounces = RenderSettings.reflectionBounces,
                    _reflectionResolution = RenderSettings.defaultReflectionResolution,
                    _subtractiveShadowColor = RenderSettings.subtractiveShadowColor,
                    _fog = RenderSettings.fog,
                    _fogMode = RenderSettings.fogMode,
                    _fogColor = RenderSettings.fogColor,
                    _fogDensity = RenderSettings.fogDensity,
                    _fogStart = RenderSettings.fogStartDistance,
                    _fogEnd = RenderSettings.fogEndDistance,
                };
            }

            public void Apply()
            {
                RenderSettings.skybox = Skybox;
                RenderSettings.ambientMode = _ambientMode;
                RenderSettings.ambientSkyColor = _ambientSky;
                RenderSettings.ambientEquatorColor = _ambientEquator;
                RenderSettings.ambientGroundColor = _ambientGround;
                RenderSettings.ambientLight = _ambientLight;
                RenderSettings.ambientIntensity = _ambientIntensity;
                RenderSettings.defaultReflectionMode = _reflectionMode;
                RenderSettings.customReflectionTexture = _customReflection;
                RenderSettings.reflectionIntensity = _reflectionIntensity;
                RenderSettings.reflectionBounces = _reflectionBounces;
                RenderSettings.defaultReflectionResolution = _reflectionResolution;
                RenderSettings.subtractiveShadowColor = _subtractiveShadowColor;
                RenderSettings.fog = _fog;
                RenderSettings.fogMode = _fogMode;
                RenderSettings.fogColor = _fogColor;
                RenderSettings.fogDensity = _fogDensity;
                RenderSettings.fogStartDistance = _fogStart;
                RenderSettings.fogEndDistance = _fogEnd;
            }
        }
#endif
    }
}
