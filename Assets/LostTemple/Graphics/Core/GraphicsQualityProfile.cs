using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Graphics
{
    public enum GraphicsPresetTier
    {
        High = 0,
        Medium = 1,
        Low = 2
    }

    /// <summary>
    /// Production quality profile asset tailored for Unity 6.4 HDRP 17.4 (RTX 5050 Laptop 8GB reference).
    /// </summary>
    [CreateAssetMenu(fileName = "GraphicsQualityProfile", menuName = "LostTemple/Graphics Quality Profile")]
    public class GraphicsQualityProfile : ScriptableObject
    {
        [Header("Identity")]
        public string profileName = "High (RTX 5050)";
        public GraphicsPresetTier tier = GraphicsPresetTier.High;
        [Tooltip("Index inside ProjectSettings > Quality (0=RT GI, 1=RT, 2=High, 3=Balanced, 4=Performant).")]
        public int unityQualityLevelIndex = 2;

        [Header("Texture & Memory")]
        [Range(0, 2)] public int globalTextureMipmapLimit = 0; // 0=Full, 1=Half, 2=Quarter
        public int textureStreamingBudgetMB = 2048;
        public AnisotropicFiltering anisotropicFiltering = AnisotropicFiltering.ForceEnable;

        [Header("Shadows")]
        public int directionalShadowResolution = 2048;
        public int localShadowResolution = 1024;
        [Range(30f, 100f)] public float shadowDistance = 75f;

        [Header("Atmosphere & Volumetrics")]
        public bool volumetricFogEnabled = true;
        [Range(0.6f, 2.0f)] public float volumetricFogMeanFreePathScale = 1.0f;
        public bool volumetricCloudsEnabled = true;
        [Range(0, 64)] public int volumetricCloudsPrimarySteps = 32;

        [Header("Screen-Space & Contact Effects")]
        public bool aoEnabled = true;
        [Range(0, 2)] public int aoQuality = 1; // 0=Low, 1=Medium, 2=High
        public bool ssrEnabled = true;
        public bool ssrTransparentEnabled = true;
        public bool contactShadowsEnabled = true;

        [Header("Vegetation & LOD")]
        [Range(0.25f, 1.0f)] public float vegetationDensity = 1.0f;
        [Range(20f, 100f)] public float foliageCullDistance = 62f;
        [Range(0.4f, 1.6f)] public float lodBias = 1.0f;

        [Header("Dynamic Resolution & Upscaling")]
        public bool dynamicResolutionEnabled = true;
        [Range(50f, 100f)] public float minRenderScale = 70f;
        [Range(70f, 100f)] public float maxRenderScale = 100f;
        [Range(70f, 100f)] public float targetRenderScale = 100f;

        [Header("Anti-Aliasing & Post Processing")]
        public HDAdditionalCameraData.AntialiasingMode antialiasingMode = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
        public bool motionBlurEnabled = false;
        public bool depthOfFieldEnabled = false;
    }
}
