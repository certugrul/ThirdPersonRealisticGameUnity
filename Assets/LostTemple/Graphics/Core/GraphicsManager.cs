using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Mutable runtime graphics settings snapshot persisted to PlayerPrefs.
    /// </summary>
    [Serializable]
    public struct RuntimeGraphicsSettings
    {
        public int presetIndex;
        public int width;
        public int height;
        public FullScreenMode fullScreenMode;
        public int vSyncCount;
        public int targetFrameRate; // -1 = unlimited
        public int textureMipmapLimit;
        public bool anisotropicEnabled;
        public int directionalShadowRes;
        public int localShadowRes;
        public float shadowDistance;
        public bool volumetricFog;
        public bool volumetricClouds;
        public bool aoEnabled;
        public bool ssrEnabled;
        public bool contactShadowsEnabled;
        public int antialiasingMode; // 0=None, 1=FXAA, 2=TAA, 3=SMAA
        public bool motionBlur;
        public bool depthOfField;
        public float vegetationDensity;
        public float lodBias;
        public bool dynamicResolution;
        public float renderScalePercent;
        public int weatherMode; // 0 = Fırtına, 1 = Güneşli

        public static RuntimeGraphicsSettings FromProfile(GraphicsQualityProfile p, int index)
        {
            return new RuntimeGraphicsSettings
            {
                presetIndex = index,
                width = Screen.width >= 1280 ? Screen.width : 1920,
                height = Screen.height >= 720 ? Screen.height : 1080,
                fullScreenMode = Screen.fullScreenMode,
                vSyncCount = 0,
                targetFrameRate = 60,
                textureMipmapLimit = p.globalTextureMipmapLimit,
                anisotropicEnabled = p.anisotropicFiltering != AnisotropicFiltering.Disable,
                directionalShadowRes = p.directionalShadowResolution,
                localShadowRes = p.localShadowResolution,
                shadowDistance = p.shadowDistance,
                volumetricFog = p.volumetricFogEnabled,
                volumetricClouds = p.volumetricCloudsEnabled,
                aoEnabled = p.aoEnabled,
                ssrEnabled = p.ssrEnabled,
                contactShadowsEnabled = p.contactShadowsEnabled,
                antialiasingMode = ModeToInt(p.antialiasingMode),
                motionBlur = p.motionBlurEnabled,
                depthOfField = p.depthOfFieldEnabled,
                vegetationDensity = p.vegetationDensity,
                lodBias = p.lodBias,
                dynamicResolution = p.dynamicResolutionEnabled,
                renderScalePercent = p.targetRenderScale,
                weatherMode = 0
            };
        }

        public static int ModeToInt(HDAdditionalCameraData.AntialiasingMode mode)
        {
            switch (mode)
            {
                case HDAdditionalCameraData.AntialiasingMode.None: return 0;
                case HDAdditionalCameraData.AntialiasingMode.FastApproximateAntialiasing: return 1;
                case HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing: return 2;
                case HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing: return 3;
                default: return 2;
            }
        }

        public static HDAdditionalCameraData.AntialiasingMode IntToMode(int v)
        {
            switch (v)
            {
                case 0: return HDAdditionalCameraData.AntialiasingMode.None;
                case 1: return HDAdditionalCameraData.AntialiasingMode.FastApproximateAntialiasing;
                case 2: return HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
                case 3: return HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing;
                default: return HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            }
        }
    }

    /// <summary>
    /// Central AAA graphics framework coordinator.
    /// Zero reflection, zero heavy Update loops, clean event-driven subsystem dispatch.
    /// </summary>
    [DisallowMultipleComponent]
    public class GraphicsManager : MonoBehaviour
    {
        public static GraphicsManager Instance { get; private set; }

        [Header("Quality Profiles (0=High, 1=Medium, 2=Low)")]
        [SerializeField] private GraphicsQualityProfile[] profiles;
        [SerializeField] private int defaultProfileIndex = 0;

        [Header("Subsystems")]
        [SerializeField] private HDRPEnvironmentController environmentController;
        [SerializeField] private VegetationDensityController vegetationController;
        [SerializeField] private TextureMemoryController textureController;
        [SerializeField] private DynamicResolutionController dynamicResController;
        [SerializeField] private FrameTimeMonitor frameTimeMonitor;
        [SerializeField] private MemoryMonitor memoryMonitor;

        public GraphicsQualityProfile[] Profiles => profiles;
        public GraphicsQualityProfile ActiveProfile => _activeProfile;
        public RuntimeGraphicsSettings CurrentSettings => _current;
        public string HardwareSummary { get; private set; }

        public event Action<GraphicsQualityProfile> OnProfileApplied;

        private const string PrefPrefix = "LT_GFX_";
        private GraphicsQualityProfile _activeProfile;
        private RuntimeGraphicsSettings _current;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            HardwareSummary = $"{SystemInfo.graphicsDeviceName} | {SystemInfo.graphicsMemorySize} MB VRAM | {SystemInfo.graphicsDeviceType} | {SystemInfo.systemMemorySize} MB RAM";

            if (environmentController == null) environmentController = GetComponent<HDRPEnvironmentController>();
            if (vegetationController == null) vegetationController = GetComponent<VegetationDensityController>();
            if (textureController == null) textureController = GetComponent<TextureMemoryController>();
            if (dynamicResController == null) dynamicResController = GetComponent<DynamicResolutionController>();
            if (frameTimeMonitor == null) frameTimeMonitor = GetComponent<FrameTimeMonitor>();
            if (memoryMonitor == null) memoryMonitor = GetComponent<MemoryMonitor>();
        }

        private void Start()
        {
            if (profiles == null || profiles.Length == 0)
            {
                Debug.LogWarning("[GraphicsManager] No GraphicsQualityProfile assets assigned.");
                return;
            }

            if (PlayerPrefs.HasKey(PrefPrefix + "Saved"))
            {
                LoadSettings();
                ApplyRuntimeSettings(_current, false);
            }
            else
            {
                ApplyProfile(Mathf.Clamp(defaultProfileIndex, 0, profiles.Length - 1), false);
            }
        }

        public void ApplyProfile(int index, bool save = false)
        {
            if (profiles == null || profiles.Length == 0) return;
            index = Mathf.Clamp(index, 0, profiles.Length - 1);
            var p = profiles[index];
            if (p == null) return;

            int prevWeather = _current.weatherMode;
            _activeProfile = p;
            _current = RuntimeGraphicsSettings.FromProfile(p, index);
            _current.weatherMode = Mathf.Clamp(prevWeather, 0, 1);

            // Switch Unity Quality Level safely when valid (without calling expensive resource reloads if unchanged)
            if (p.unityQualityLevelIndex >= 0 && p.unityQualityLevelIndex < QualitySettings.names.Length &&
                QualitySettings.GetQualityLevel() != p.unityQualityLevelIndex)
            {
                QualitySettings.SetQualityLevel(p.unityQualityLevelIndex, true);
            }

            ApplyRuntimeSettings(_current, save);
            OnProfileApplied?.Invoke(p);
        }

        public void ApplyRuntimeSettings(RuntimeGraphicsSettings s, bool save)
        {
            _current = s;
            if (profiles != null && s.presetIndex >= 0 && s.presetIndex < profiles.Length)
                _activeProfile = profiles[s.presetIndex];

            // Display & pacing
            if (s.width >= 1280 && s.height >= 720 &&
                (Screen.width != s.width || Screen.height != s.height || Screen.fullScreenMode != s.fullScreenMode))
            {
                Screen.SetResolution(s.width, s.height, s.fullScreenMode);
            }
            QualitySettings.vSyncCount = Mathf.Clamp(s.vSyncCount, 0, 2);
            Application.targetFrameRate = s.vSyncCount > 0 ? -1 : s.targetFrameRate;

            // Textures & 8 GB VRAM streaming budget
            int budgetMB = _activeProfile != null ? _activeProfile.textureStreamingBudgetMB : 2048;
            if (textureController != null)
                textureController.Apply(s.textureMipmapLimit, budgetMB, s.anisotropicEnabled);

            // HDRP environment, shadows, volumetrics, AA & post
            int cloudSteps = _activeProfile != null ? _activeProfile.volumetricCloudsPrimarySteps : 32;
            float fogScale = _activeProfile != null ? _activeProfile.volumetricFogMeanFreePathScale : 1f;
            int aoQual = _activeProfile != null ? _activeProfile.aoQuality : 1;
            bool ssrTrans = _activeProfile != null ? _activeProfile.ssrTransparentEnabled : s.ssrEnabled;

            if (environmentController != null)
                environmentController.Apply(s, cloudSteps, fogScale, aoQual, ssrTrans);

            // Vegetation density, culling & LOD
            float cullDist = _activeProfile != null ? _activeProfile.foliageCullDistance : 62f;
            if (vegetationController != null)
                vegetationController.Apply(s.vegetationDensity, cullDist, s.lodBias);

            // Dynamic resolution (TAAU 70%-100% with GPU hysteresis)
            float minScale = _activeProfile != null ? _activeProfile.minRenderScale : 70f;
            float maxScale = _activeProfile != null ? _activeProfile.maxRenderScale : 100f;
            if (dynamicResController != null)
                dynamicResController.Configure(s.dynamicResolution, minScale, maxScale, s.renderScalePercent);

            if (save)
                SaveSettings();
        }

        public void SetWeatherMode(int mode, bool save = false)
        {
            _current.weatherMode = Mathf.Clamp(mode, 0, 1);
            ApplyRuntimeSettings(_current, save);
        }

        public void SaveSettings()
        {
            PlayerPrefs.SetInt(PrefPrefix + "Saved", 1);
            PlayerPrefs.SetInt(PrefPrefix + "Preset", _current.presetIndex);
            PlayerPrefs.SetInt(PrefPrefix + "W", _current.width);
            PlayerPrefs.SetInt(PrefPrefix + "H", _current.height);
            PlayerPrefs.SetInt(PrefPrefix + "FS", (int)_current.fullScreenMode);
            PlayerPrefs.SetInt(PrefPrefix + "VSync", _current.vSyncCount);
            PlayerPrefs.SetInt(PrefPrefix + "FPSLim", _current.targetFrameRate);
            PlayerPrefs.SetInt(PrefPrefix + "TexMip", _current.textureMipmapLimit);
            PlayerPrefs.SetInt(PrefPrefix + "Aniso", _current.anisotropicEnabled ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "DirShad", _current.directionalShadowRes);
            PlayerPrefs.SetInt(PrefPrefix + "LocShad", _current.localShadowRes);
            PlayerPrefs.SetFloat(PrefPrefix + "ShadDist", _current.shadowDistance);
            PlayerPrefs.SetInt(PrefPrefix + "VFog", _current.volumetricFog ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "VClouds", _current.volumetricClouds ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "AO", _current.aoEnabled ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "SSR", _current.ssrEnabled ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "CShad", _current.contactShadowsEnabled ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "AA", _current.antialiasingMode);
            PlayerPrefs.SetInt(PrefPrefix + "MBlur", _current.motionBlur ? 1 : 0);
            PlayerPrefs.SetInt(PrefPrefix + "DoF", _current.depthOfField ? 1 : 0);
            PlayerPrefs.SetFloat(PrefPrefix + "Veg", _current.vegetationDensity);
            PlayerPrefs.SetFloat(PrefPrefix + "LOD", _current.lodBias);
            PlayerPrefs.SetInt(PrefPrefix + "DynRes", _current.dynamicResolution ? 1 : 0);
            PlayerPrefs.SetFloat(PrefPrefix + "RScale", _current.renderScalePercent);
            PlayerPrefs.SetInt(PrefPrefix + "Weather", _current.weatherMode);
            PlayerPrefs.Save();
        }

        private void LoadSettings()
        {
            int idx = Mathf.Clamp(PlayerPrefs.GetInt(PrefPrefix + "Preset", defaultProfileIndex), 0, profiles.Length - 1);
            var def = RuntimeGraphicsSettings.FromProfile(profiles[idx], idx);
            _current = new RuntimeGraphicsSettings
            {
                presetIndex = idx,
                width = PlayerPrefs.GetInt(PrefPrefix + "W", def.width),
                height = PlayerPrefs.GetInt(PrefPrefix + "H", def.height),
                fullScreenMode = (FullScreenMode)PlayerPrefs.GetInt(PrefPrefix + "FS", (int)def.fullScreenMode),
                vSyncCount = PlayerPrefs.GetInt(PrefPrefix + "VSync", def.vSyncCount),
                targetFrameRate = PlayerPrefs.GetInt(PrefPrefix + "FPSLim", def.targetFrameRate),
                textureMipmapLimit = PlayerPrefs.GetInt(PrefPrefix + "TexMip", def.textureMipmapLimit),
                anisotropicEnabled = PlayerPrefs.GetInt(PrefPrefix + "Aniso", def.anisotropicEnabled ? 1 : 0) == 1,
                directionalShadowRes = PlayerPrefs.GetInt(PrefPrefix + "DirShad", def.directionalShadowRes),
                localShadowRes = PlayerPrefs.GetInt(PrefPrefix + "LocShad", def.localShadowRes),
                shadowDistance = PlayerPrefs.GetFloat(PrefPrefix + "ShadDist", def.shadowDistance),
                volumetricFog = PlayerPrefs.GetInt(PrefPrefix + "VFog", def.volumetricFog ? 1 : 0) == 1,
                volumetricClouds = PlayerPrefs.GetInt(PrefPrefix + "VClouds", def.volumetricClouds ? 1 : 0) == 1,
                aoEnabled = PlayerPrefs.GetInt(PrefPrefix + "AO", def.aoEnabled ? 1 : 0) == 1,
                ssrEnabled = PlayerPrefs.GetInt(PrefPrefix + "SSR", def.ssrEnabled ? 1 : 0) == 1,
                contactShadowsEnabled = PlayerPrefs.GetInt(PrefPrefix + "CShad", def.contactShadowsEnabled ? 1 : 0) == 1,
                antialiasingMode = PlayerPrefs.GetInt(PrefPrefix + "AA", def.antialiasingMode),
                motionBlur = PlayerPrefs.GetInt(PrefPrefix + "MBlur", def.motionBlur ? 1 : 0) == 1,
                depthOfField = PlayerPrefs.GetInt(PrefPrefix + "DoF", def.depthOfField ? 1 : 0) == 1,
                vegetationDensity = PlayerPrefs.GetFloat(PrefPrefix + "Veg", def.vegetationDensity),
                lodBias = PlayerPrefs.GetFloat(PrefPrefix + "LOD", def.lodBias),
                dynamicResolution = PlayerPrefs.GetInt(PrefPrefix + "DynRes", def.dynamicResolution ? 1 : 0) == 1,
                renderScalePercent = PlayerPrefs.GetFloat(PrefPrefix + "RScale", def.renderScalePercent),
                weatherMode = Mathf.Clamp(PlayerPrefs.GetInt(PrefPrefix + "Weather", def.weatherMode), 0, 1)
            };
        }

        public void RestoreDefaults()
        {
            PlayerPrefs.DeleteKey(PrefPrefix + "Saved");
            ApplyProfile(Mathf.Clamp(defaultProfileIndex, 0, profiles.Length - 1), false);
        }
    }
}
