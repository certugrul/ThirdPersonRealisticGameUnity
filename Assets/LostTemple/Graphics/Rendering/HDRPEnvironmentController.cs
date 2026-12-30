using System.Collections.Generic;
using LostTemple.Environment;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Runtime HDRP Volume, shadow resolution, volumetric fog/cloud, AO, SSR, contact shadow,
    /// anti-aliasing and post-processing controller. Clones the VolumeProfile at runtime so
    /// project assets on disk are never dirtied.
    /// </summary>
    [DisallowMultipleComponent]
    public class HDRPEnvironmentController : MonoBehaviour
    {
        private Volume _globalVolume;
        private VolumeProfile _runtimeProfile;
        private VisualEnvironment _visualEnv;
        private PhysicallyBasedSky _sky;
        private CloudLayer _cloudLayer;
        private Fog _fog;
        private VolumetricClouds _clouds;
        private ScreenSpaceAmbientOcclusion _ao;
        private ScreenSpaceReflection _ssr;
        private ContactShadows _contact;
        private HDShadowSettings _shadows;
        private MicroShadowing _microShadows;
        private IndirectLightingController _indirectLighting;
        private ColorAdjustments _colorAdj;
        private SplitToning _splitToning;
        private ShadowsMidtonesHighlights _smh;
        private Vignette _vignette;
        private Bloom _bloom;
        private Exposure _exposure;
        private MotionBlur _motionBlur;
        private DepthOfField _dof;

        private Light _sunLight;
        private HDAdditionalLightData _hdSun;
        private WindZone _windZone;
        private StormWeatherController _stormController;
        private Renderer[] _puddleRenderers;
        private Light[] _streetLamps;
        private HDAdditionalReflectionData[] _reflectionProbes;
        private int _lastWeatherMode = -1;
        private bool _sceneRefsCached;

        private float _baseFogMeanFreePath = 21f;
        private float _baseAoIntensity = 1.30f;
        private bool _initialized;

        private void OnDestroy()
        {
            if (_runtimeProfile != null)
                Destroy(_runtimeProfile);
        }

        private void EnsureVolumeClone()
        {
            if (_initialized) return;

            var vols = FindObjectsByType<Volume>();
            for (int i = 0; i < vols.Length; i++)
            {
                if (vols[i].isGlobal && vols[i].sharedProfile != null)
                {
                    _globalVolume = vols[i];
                    break;
                }
            }

            if (_globalVolume == null || _globalVolume.sharedProfile == null)
                return;

            _runtimeProfile = Instantiate(_globalVolume.sharedProfile);
            _runtimeProfile.name = _globalVolume.sharedProfile.name + "_RuntimeClone";
            _globalVolume.profile = _runtimeProfile;

            _runtimeProfile.TryGet(out _visualEnv);
            _runtimeProfile.TryGet(out _sky);
            _runtimeProfile.TryGet(out _cloudLayer);
            _runtimeProfile.TryGet(out _fog);
            _runtimeProfile.TryGet(out _clouds);
            _runtimeProfile.TryGet(out _ao);
            _runtimeProfile.TryGet(out _ssr);
            _runtimeProfile.TryGet(out _contact);
            _runtimeProfile.TryGet(out _shadows);
            if (!_runtimeProfile.TryGet(out _microShadows))
                _microShadows = _runtimeProfile.Add<MicroShadowing>(true);
            if (!_runtimeProfile.TryGet(out _indirectLighting))
                _indirectLighting = _runtimeProfile.Add<IndirectLightingController>(true);
            _runtimeProfile.TryGet(out _colorAdj);
            _runtimeProfile.TryGet(out _splitToning);
            if (!_runtimeProfile.TryGet(out _smh))
                _smh = _runtimeProfile.Add<ShadowsMidtonesHighlights>(true);
            _runtimeProfile.TryGet(out _vignette);
            _runtimeProfile.TryGet(out _bloom);
            _runtimeProfile.TryGet(out _exposure);
            _runtimeProfile.TryGet(out _motionBlur);
            _runtimeProfile.TryGet(out _dof);

            if (_fog != null) _baseFogMeanFreePath = _fog.meanFreePath.value;
            if (_ao != null) _baseAoIntensity = _ao.intensity.value;

            _initialized = true;
        }

        private void EnsureSceneRefs()
        {
            if (_sceneRefsCached) return;

            var sunGo = GameObject.Find("Sun Light");
            if (sunGo != null)
            {
                _sunLight = sunGo.GetComponent<Light>();
                _hdSun = sunGo.GetComponent<HDAdditionalLightData>();
            }
            _windZone = FindAnyObjectByType<WindZone>();
            _stormController = FindAnyObjectByType<StormWeatherController>();

            var puddles = new List<Renderer>(16);
            var meshRenderers = FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include);
            for (int i = 0; i < meshRenderers.Length; i++)
            {
                var r = meshRenderers[i];
                if (r != null && r.name.StartsWith("WetPuddle_"))
                    puddles.Add(r);
            }
            _puddleRenderers = puddles.ToArray();

            var lamps = new List<Light>(8);
            var allLights = FindObjectsByType<Light>(FindObjectsInactive.Include);
            for (int i = 0; i < allLights.Length; i++)
            {
                var l = allLights[i];
                if (l != null && l.name.StartsWith("LampLight_"))
                    lamps.Add(l);
            }
            _streetLamps = lamps.ToArray();

            _reflectionProbes = FindObjectsByType<HDAdditionalReflectionData>(FindObjectsInactive.Exclude);
            _sceneRefsCached = true;
        }

        public void Apply(RuntimeGraphicsSettings s, int cloudPrimarySteps, float fogMfpScale, int aoQuality, bool ssrTransparent)
        {
            EnsureVolumeClone();
            EnsureSceneRefs();

            ApplyWeather(s.weatherMode, s, cloudPrimarySteps, fogMfpScale);

            if (_fog != null)
            {
                _fog.enabled.Override(true);
                _fog.enableVolumetricFog.Override(s.volumetricFog);
            }

            if (_clouds != null)
            {
                bool enableClouds = s.volumetricClouds && cloudPrimarySteps > 0;
                _clouds.enable.Override(enableClouds);
                if (enableClouds)
                    _clouds.numPrimarySteps.Override(Mathf.Clamp(cloudPrimarySteps, 12, 64));
            }

            if (_ao != null)
            {
                _ao.active = s.aoEnabled;
                _ao.intensity.Override(s.aoEnabled ? _baseAoIntensity : 0f);
                _ao.quality.Override(Mathf.Clamp(aoQuality, 0, 2));
            }

            if (_ssr != null)
            {
                _ssr.enabled.Override(s.ssrEnabled);
                _ssr.enabledTransparent.Override(s.ssrEnabled && ssrTransparent);
            }

            if (_contact != null)
            {
                _contact.enable.Override(s.contactShadowsEnabled);
            }

            if (_shadows != null)
            {
                _shadows.maxShadowDistance.Override(Mathf.Clamp(s.shadowDistance, 30f, 100f));
                _shadows.cascadeShadowSplitCount.Override(s.shadowDistance <= 42f ? 2 : 3);
            }

            if (_motionBlur != null)
                _motionBlur.active = s.motionBlur;

            if (_dof != null)
                _dof.active = s.depthOfField;

            // Shadow resolutions on directional sun & shadow-casting local floodlights
            var lights = FindObjectsByType<Light>(FindObjectsInactive.Include);
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i];
                if (l == null) continue;
                var hd = l.GetComponent<HDAdditionalLightData>();
                if (hd == null) continue;

                if (l.type == LightType.Directional && l.shadows != LightShadows.None)
                {
                    hd.SetShadowResolution(Mathf.Clamp(s.directionalShadowRes, 512, 4096));
                }
                else if (l.shadows != LightShadows.None)
                {
                    hd.SetShadowResolution(Mathf.Clamp(s.localShadowRes, 256, 2048));
                }
            }

            // Camera anti-aliasing & crisp TAA sharpening
            var cam = Camera.main;
            if (cam != null)
            {
                var hdCam = cam.GetComponent<HDAdditionalCameraData>();
                if (hdCam != null)
                {
                    hdCam.antialiasing = RuntimeGraphicsSettings.IntToMode(s.antialiasingMode);
                    hdCam.taaSharpenStrength = 0.25f;
                    hdCam.allowDynamicResolution = true;
                }
            }
        }

        private void ApplyWeather(int weatherMode, RuntimeGraphicsSettings s, int cloudPrimarySteps, float fogMfpScale)
        {
            bool sunny = weatherMode == 1;
            float mfpScale = Mathf.Clamp(fogMfpScale, 0.5f, 2.5f);

            if (sunny)
            {
                // Ultra AAA Golden-Hour Pacific Northwest lighting: low 3/4 cross-raking sun for long shadows & godrays
                if (_sunLight != null)
                {
                    _sunLight.transform.rotation = Quaternion.Euler(20f, 262f, 0f);
                    _sunLight.intensity = 115000f;
                    _sunLight.useColorTemperature = true;
                    _sunLight.colorTemperature = 5200f;
                    _sunLight.color = Color.white;
                }
                if (_hdSun != null) _hdSun.volumetricDimmer = 1.65f;

                if (_visualEnv != null) _visualEnv.windSpeed.Override(22f);
                if (_sky != null)
                {
                    _sky.updateMode.Override(EnvironmentUpdateMode.OnChanged);
                    _sky.airTint.Override(new Color(0.72f, 0.88f, 1.0f));
                    _sky.aerosolDensity.Override(0.16f);
                    _sky.aerosolTint.Override(new Color(1.0f, 0.88f, 0.70f));
                    _sky.colorSaturation.Override(1.25f);
                }
                if (_cloudLayer != null)
                {
                    _cloudLayer.opacity.Override(0.0f);
                    _cloudLayer.layerA.tint.Override(new Color(1.0f, 0.98f, 0.94f));
                    _cloudLayer.layerA.exposure.Override(1.0f);
                }
                if (_clouds != null)
                {
                    _clouds.cloudPreset = VolumetricClouds.CloudPresets.Sparse;
                    _clouds.sunLightDimmer.Override(1.0f);
                    _clouds.ambientLightProbeDimmer.Override(1.25f);
                }
                if (_fog != null)
                {
                    _fog.meanFreePath.Override(115f * mfpScale);
                    _fog.maximumHeight.Override(42f);
                    _fog.albedo.Override(new Color(1.0f, 0.95f, 0.86f));
                    _fog.anisotropy.Override(0.75f);
                }
                if (_microShadows != null)
                {
                    _microShadows.enable.Override(true);
                    _microShadows.opacity.Override(0.88f);
                }
                if (_indirectLighting != null)
                {
                    _indirectLighting.indirectDiffuseLightingMultiplier.Override(1.50f);
                    _indirectLighting.reflectionLightingMultiplier.Override(1.20f);
                }
                if (_colorAdj != null)
                {
                    _colorAdj.contrast.Override(16f);
                    _colorAdj.saturation.Override(14f);
                    _colorAdj.colorFilter.Override(new Color(1.0f, 0.99f, 0.97f));
                }
                if (_splitToning != null)
                {
                    _splitToning.shadows.Override(new Color(0.32f, 0.42f, 0.56f));
                    _splitToning.highlights.Override(new Color(1.0f, 0.92f, 0.78f));
                    _splitToning.balance.Override(12f);
                }
                if (_smh != null)
                {
                    _smh.shadows.Override(new Vector4(0.94f, 0.98f, 1.04f, 0.04f));
                    _smh.midtones.Override(new Vector4(1.01f, 1.00f, 0.98f, 0.02f));
                    _smh.highlights.Override(new Vector4(1.05f, 1.01f, 0.94f, 0.04f));
                }
                if (_exposure != null)
                {
                    _exposure.limitMin.Override(1.0f);
                    _exposure.limitMax.Override(16.0f);
                    _exposure.compensation.Override(0.45f);
                }
                if (_bloom != null)
                {
                    _bloom.threshold.Override(1.30f);
                    _bloom.intensity.Override(0.22f);
                    _bloom.scatter.Override(0.68f);
                }
                if (_vignette != null) _vignette.intensity.Override(0.18f);
                if (_windZone != null)
                {
                    _windZone.windMain = 0.35f;
                    _windZone.windTurbulence = 0.25f;
                }
                SetStreetLampsEnabled(false);
                SetPuddlesEnabled(false);
                if (_stormController != null) _stormController.SetStormActive(false);
            }
            else
            {
                // Ultra AAA Rainy Night / Storm (TLOU2 / Alan Wake 2): low 3/4 cross-raking moonlight + deep midnight mist
                if (_sunLight != null)
                {
                    _sunLight.transform.rotation = Quaternion.Euler(24f, 258f, 0f);
                    _sunLight.intensity = 2400f;
                    _sunLight.useColorTemperature = true;
                    _sunLight.colorTemperature = 10500f;
                    _sunLight.color = Color.white;
                }
                if (_hdSun != null) _hdSun.volumetricDimmer = 2.1f;

                if (_visualEnv != null) _visualEnv.windSpeed.Override(85f);
                if (_sky != null)
                {
                    _sky.updateMode.Override(EnvironmentUpdateMode.OnChanged);
                    _sky.airTint.Override(new Color(0.14f, 0.24f, 0.36f));
                    _sky.aerosolDensity.Override(0.55f);
                    _sky.aerosolTint.Override(new Color(0.16f, 0.26f, 0.38f));
                    _sky.colorSaturation.Override(0.75f);
                }
                if (_cloudLayer != null)
                {
                    _cloudLayer.opacity.Override(0.78f);
                    _cloudLayer.layerA.tint.Override(new Color(0.18f, 0.26f, 0.34f));
                    _cloudLayer.layerA.exposure.Override(0.45f);
                }
                if (_clouds != null)
                {
                    _clouds.cloudPreset = VolumetricClouds.CloudPresets.Stormy;
                    _clouds.sunLightDimmer.Override(0.45f);
                    _clouds.ambientLightProbeDimmer.Override(0.85f);
                }
                if (_fog != null)
                {
                    _fog.meanFreePath.Override(32f * mfpScale);
                    _fog.maximumHeight.Override(46f);
                    _fog.albedo.Override(new Color(0.24f, 0.34f, 0.44f));
                    _fog.anisotropy.Override(0.72f);
                }
                if (_microShadows != null)
                {
                    _microShadows.enable.Override(true);
                    _microShadows.opacity.Override(0.92f);
                }
                if (_indirectLighting != null)
                {
                    _indirectLighting.indirectDiffuseLightingMultiplier.Override(1.10f);
                    _indirectLighting.reflectionLightingMultiplier.Override(1.45f);
                }
                if (_colorAdj != null)
                {
                    _colorAdj.contrast.Override(18f);
                    _colorAdj.saturation.Override(-14f);
                    _colorAdj.colorFilter.Override(new Color(0.84f, 0.92f, 1.0f));
                }
                if (_splitToning != null)
                {
                    _splitToning.shadows.Override(new Color(0.10f, 0.20f, 0.34f));
                    _splitToning.highlights.Override(new Color(0.86f, 0.92f, 1.0f));
                    _splitToning.balance.Override(-12f);
                }
                if (_smh != null)
                {
                    _smh.shadows.Override(new Vector4(0.90f, 0.96f, 1.06f, 0.03f));
                    _smh.midtones.Override(new Vector4(0.96f, 0.99f, 1.03f, 0.0f));
                    _smh.highlights.Override(new Vector4(1.02f, 1.01f, 0.98f, 0.02f));
                }
                if (_exposure != null)
                {
                    _exposure.limitMin.Override(-0.5f);
                    _exposure.limitMax.Override(12.0f);
                    _exposure.compensation.Override(0.15f);
                }
                if (_bloom != null)
                {
                    _bloom.threshold.Override(1.25f);
                    _bloom.intensity.Override(0.26f);
                    _bloom.scatter.Override(0.72f);
                }
                if (_vignette != null)
                {
                    _vignette.intensity.Override(0.28f);
                    _vignette.smoothness.Override(0.52f);
                }
                if (_windZone != null)
                {
                    _windZone.windMain = 1.15f;
                    _windZone.windTurbulence = 0.75f;
                }
                SetStreetLampsEnabled(true);
                SetPuddlesEnabled(true);
                if (_stormController != null)
                {
                    _stormController.SetBaseMoonLux(2400f);
                    _stormController.SetStormActive(true);
                }
            }

            // Force HDRP to refresh cached dynamic sky IBL, ambient probe & reflection probes when weather actually changes
            if (_lastWeatherMode != weatherMode)
            {
                _lastWeatherMode = weatherMode;
                if (RenderPipelineManager.currentPipeline is HDRenderPipeline hdrp)
                    hdrp.RequestSkyEnvironmentUpdate();
                DynamicGI.UpdateEnvironment();

                StopCoroutine(nameof(RefreshReflectionProbesNextFrames));
                StartCoroutine(nameof(RefreshReflectionProbesNextFrames));
            }
        }

        private System.Collections.IEnumerator RefreshReflectionProbesNextFrames()
        {
            // Wait 2 frames so HDRP updates the dynamic sky cubemap and sun/cloud state before baking probes
            yield return null;
            yield return null;

            if (RenderPipelineManager.currentPipeline is HDRenderPipeline hdrp)
                hdrp.RequestSkyEnvironmentUpdate();

            if (_reflectionProbes == null) yield break;
            for (int i = 0; i < _reflectionProbes.Length; i++)
            {
                var probe = _reflectionProbes[i];
                if (probe == null || !probe.enabled) continue;
                if (probe.mode == ProbeSettings.Mode.Realtime)
                {
                    probe.realtimeMode = ProbeSettings.RealtimeMode.OnDemand;
                    probe.RequestRenderNextUpdate();
                }
            }
        }

        private void SetPuddlesEnabled(bool enabled)
        {
            if (_puddleRenderers == null) return;
            for (int i = 0; i < _puddleRenderers.Length; i++)
            {
                var r = _puddleRenderers[i];
                if (r != null && r.enabled != enabled)
                    r.enabled = enabled;
            }
        }

        private void SetStreetLampsEnabled(bool enabled)
        {
            if (_streetLamps == null) return;
            for (int i = 0; i < _streetLamps.Length; i++)
            {
                var l = _streetLamps[i];
                if (l == null) continue;
                if (enabled)
                {
                    l.useColorTemperature = true;
                    l.colorTemperature = 3200f;
                    l.color = Color.white;
                    l.intensity = 1800f;
                    l.range = 17.5f;
                    var hd = l.GetComponent<HDAdditionalLightData>();
                    if (hd != null)
                    {
                        hd.affectsVolumetric = true;
                        hd.volumetricDimmer = 1.75f;
                    }
                }
                if (l.enabled != enabled)
                    l.enabled = enabled;
            }
        }
    }
}
