using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Environment
{
    /// <summary>
    /// TLOU Part II–style dynamic storm weather system:
    /// - Camera-following heavy slanted rain streaks, ground splash pops, and drifting rain mist.
    /// - Periodic jagged 3D lightning bolts + volumetric directional sky flashes + multi-flicker envelope.
    /// - Distance-delayed procedural thunderclaps, heavy rain bed, howling wind gusts (synced to EnvironmentWindManager).
    /// - Active rainfall puddle ripple churn and subtle flickering storm-damaged facility/street lamps.
    /// - Optional DualSense rumble pulse on thunderclaps (zero edits to Player/DualSense scripts).
    /// </summary>
    [DisallowMultipleComponent]
    public class StormWeatherController : MonoBehaviour
    {
        private struct PendingThunder
        {
            public float TriggerTime;
            public bool CloseStrike;
            public float Strength;
        }

        [Header("Scene References")]
        [SerializeField] private Light sunLight;
        [SerializeField] private Light lightningLight;
        [SerializeField] private Light[] flickeringLamps;
        [SerializeField] private Material puddleMaterial;
        [SerializeField] private Transform facilityTransform;

        [Header("Lightning Settings")]
        [SerializeField] private float minLightningInterval = 16f;
        [SerializeField] private float maxLightningInterval = 28f;
        [SerializeField] private float firstStrikeDelay = 9f;
        [SerializeField] private float baseOvercastLux = 5800f;

        [Header("Audio Volumes")]
        [SerializeField] [Range(0f, 1f)] private float rainVolume = 0.34f;
        [SerializeField] [Range(0f, 1f)] private float windVolume = 0.28f;
        [SerializeField] [Range(0f, 1f)] private float thunderVolume = 0.65f;
        [SerializeField] private bool enableDualSenseThunder = true;

        [Header("Puddle Churn")]
        [SerializeField] private Vector2 rippleSpeed = new Vector2(0.24f, 0.17f);

        private Transform _rainRoot;
        private Transform _splashRoot;
        private Transform _mistRoot;
        private ParticleSystem _rainPS;
        private ParticleSystem _splashPS;
        private ParticleSystem _mistPS;
        private Camera _cachedCam;

        private Bounds[] _puddleBounds;
        private readonly List<int> _nearbyPuddleIdx = new List<int>(16);
        private float _puddleRippleAcc;
        private float _groundImpactAcc;

        // Real-time GPU normal-map wave ripple pipeline for puddles
        private RenderTexture _rippleNormalRT;
        private Material _rippleGenMat;
        private Texture _origPuddleNormalMap;
        private float _origPuddleNormalScale;
        private Vector2 _origPuddleNormalTiling;
        private Vector2 _origPuddleNormalOffset;
        private bool _origPuddleSaved;

        private LineRenderer _boltMain;
        private LineRenderer _boltBranchA;
        private LineRenderer _boltBranchB;
        private Material _boltMat;

        private AudioSource _rainSource;
        private AudioSource _windSource;
        private AudioSource _thunderSource;
        private AudioClip _closeThunderClip;
        private AudioClip _distantThunderClip;

        private readonly List<PendingThunder> _pendingThunders = new List<PendingThunder>(4);
        private float[] _baseLampIntensities;
        private float _nextLightningTimer;
        private float _flashElapsed = -1f;
        private float _flashDuration = 0.35f;
        private float _flashPeakLux = 42000f;
        private bool _flashClose = true;
        private float _flickerSeed;
        private LostTemple.Player.DualSenseController _dualSense;

        private Texture2D _rainTex;
        private Texture2D _softCircleTex;
        private Material _rainMat;
        private Material _splashMat;
        private Material _mistMat;
        private bool _stormActive = true;
        private bool _started;

        public bool IsStormActive => _stormActive;

        public void SetBaseMoonLux(float lux)
        {
            baseOvercastLux = Mathf.Max(0f, lux);
        }

        private void Start()
        {
            _flickerSeed = Random.Range(0f, 100f);
            _nextLightningTimer = firstStrikeDelay;
            _dualSense = FindAnyObjectByType<LostTemple.Player.DualSenseController>();

            if (sunLight != null && _stormActive)
                baseOvercastLux = sunLight.intensity;

            if (lightningLight != null)
            {
                lightningLight.enabled = false;
                lightningLight.intensity = 0f;
            }

            if (flickeringLamps != null && flickeringLamps.Length > 0)
            {
                _baseLampIntensities = new float[flickeringLamps.Length];
                for (int i = 0; i < flickeringLamps.Length; i++)
                    _baseLampIntensities[i] = flickeringLamps[i] != null ? flickeringLamps[i].intensity : 0f;
            }

            _rainTex = CreateRainStreakTexture();
            _softCircleTex = CreateSoftCircleTexture();

            CachePuddleBounds();
            InitRippleNormalPipeline();
            CreateRainSystems();
            CreateLightningBoltRenderers();
            CreateStormAudio();

            _started = true;
            if (_stormActive)
                ApplyPuddleRippleTexture(true);
            else
                ApplyStormState(false);
        }

        public void SetStormActive(bool active)
        {
            _stormActive = active;
            if (!_started) return;
            ApplyStormState(active);
        }

        private void ApplyStormState(bool active)
        {
            if (!active)
            {
                if (_rainPS != null) _rainPS.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (_splashPS != null) _splashPS.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                if (_mistPS != null) _mistPS.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                _puddleRippleAcc = 0f;
                _groundImpactAcc = 0f;
                ApplyPuddleRippleTexture(false);

                SetBoltVisible(false);
                _flashElapsed = -1f;
                _pendingThunders.Clear();
                if (lightningLight != null)
                {
                    lightningLight.enabled = false;
                    lightningLight.intensity = 0f;
                }

                if (_rainSource != null && _rainSource.isPlaying)
                    _rainSource.Stop();
                if (_windSource != null)
                {
                    _windSource.volume = windVolume * 0.18f;
                    _windSource.pitch = 0.85f;
                }

                EnvironmentWindManager.GlobalGustMultiplier = 0.65f;

                if (flickeringLamps != null && _baseLampIntensities != null)
                {
                    for (int i = 0; i < flickeringLamps.Length; i++)
                    {
                        var lp = flickeringLamps[i];
                        if (lp != null && lp.enabled && _baseLampIntensities[i] > 0.01f)
                            lp.intensity = _baseLampIntensities[i];
                    }
                }
            }
            else
            {
                if (_rainPS != null && !_rainPS.isPlaying) _rainPS.Play();
                if (_splashPS != null && !_splashPS.isPlaying) _splashPS.Play();
                if (_mistPS != null && !_mistPS.isPlaying) _mistPS.Play();
                ApplyPuddleRippleTexture(true);

                if (_rainSource != null && !_rainSource.isPlaying)
                {
                    _rainSource.volume = rainVolume;
                    _rainSource.Play();
                }
                if (_windSource != null)
                {
                    if (!_windSource.isPlaying) _windSource.Play();
                    _windSource.volume = windVolume;
                    _windSource.pitch = 1.0f;
                }

                _nextLightningTimer = Mathf.Min(_nextLightningTimer, 8f);
            }
        }

        private void OnDisable()
        {
            EnvironmentWindManager.GlobalGustMultiplier = 1.0f;
            if (lightningLight != null)
            {
                lightningLight.enabled = false;
                lightningLight.intensity = 0f;
            }
        }

        private void OnDestroy()
        {
            ApplyPuddleRippleTexture(false);
            if (_rippleNormalRT != null)
            {
                _rippleNormalRT.Release();
                Destroy(_rippleNormalRT);
            }
            if (_rippleGenMat != null) Destroy(_rippleGenMat);
            if (_rainTex != null) Destroy(_rainTex);
            if (_softCircleTex != null) Destroy(_softCircleTex);
            if (_rainMat != null) Destroy(_rainMat);
            if (_splashMat != null) Destroy(_splashMat);
            if (_mistMat != null) Destroy(_mistMat);
            if (_boltMat != null) Destroy(_boltMat);
        }

        public void TriggerLightningNow(bool closeStrike = true)
        {
            _flashClose = closeStrike;
            _flashElapsed = 0f;
            _flashDuration = closeStrike ? Random.Range(0.28f, 0.44f) : Random.Range(0.24f, 0.38f);
            _flashPeakLux = closeStrike ? Random.Range(38000f, 55000f) : Random.Range(24000f, 34000f);

            BuildAndPositionBolt(closeStrike);
            SetBoltVisible(true);

            if (lightningLight != null)
            {
                lightningLight.enabled = true;
                lightningLight.intensity = _flashPeakLux;
            }
            if (sunLight != null)
                sunLight.intensity = baseOvercastLux + (_flashPeakLux * 0.25f);
            if (_boltMat != null)
            {
                Color hdr = new Color(4.5f, 5.8f, 9.0f, 1.0f);
                if (_boltMat.HasProperty("_UnlitColor")) _boltMat.SetColor("_UnlitColor", hdr);
                else _boltMat.color = hdr;
            }

            _pendingThunders.Add(new PendingThunder
            {
                TriggerTime = Time.time + (closeStrike ? Random.Range(0.32f, 0.72f) : Random.Range(1.1f, 2.0f)),
                CloseStrike = closeStrike,
                Strength = closeStrike ? Random.Range(0.85f, 1.0f) : Random.Range(0.45f, 0.70f)
            });

            _nextLightningTimer = Random.Range(minLightningInterval, maxLightningInterval);
        }

        private void Update()
        {
            if (!_stormActive) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (_cachedCam == null) _cachedCam = Camera.main;
            Vector3 camPos = _cachedCam != null ? _cachedCam.transform.position : Vector3.zero;

            // Follow camera smoothly with rain/mist volumes (splashes & ripples emit directly at surface hits)
            if (_rainRoot != null) _rainRoot.position = new Vector3(camPos.x, camPos.y + 11.5f, camPos.z);
            if (_mistRoot != null) _mistRoot.position = new Vector3(camPos.x, camPos.y + 1.8f, camPos.z);

            EmitSurfaceRipplesAndSplashes(camPos, _cachedCam != null ? _cachedCam.transform.forward : Vector3.forward, dt);

            // Dynamic storm wind gusts synced across audio & trees
            float gustWave = 0.5f + 0.5f * Mathf.Sin(Time.time * 0.42f) * 0.7f + (Mathf.PerlinNoise(Time.time * 0.31f, 7.3f) - 0.5f) * 0.6f;
            gustWave = Mathf.Clamp01(gustWave);
            EnvironmentWindManager.GlobalGustMultiplier = Mathf.Lerp(1.5f, 2.9f, gustWave);

            if (_windSource != null)
            {
                _windSource.volume = windVolume * Mathf.Lerp(0.75f, 1.25f, gustWave);
                _windSource.pitch = Mathf.Lerp(0.88f, 1.16f, gustWave);
            }

            // Real-time GPU normal-map raindrop waves bending streetlamp/moon/flashlight reflections on every puddle
            if (_rippleNormalRT != null && _rippleGenMat != null)
            {
                _rippleGenMat.SetFloat("_RippleTime", Time.time);
                _rippleGenMat.SetFloat("_RippleStrength", 1.0f);
                _rippleGenMat.SetVector("_WindOffset", new Vector4(Time.time * rippleSpeed.x * 0.15f, Time.time * rippleSpeed.y * 0.15f, 0f, 0f));
                UnityEngine.Graphics.Blit(null, _rippleNormalRT, _rippleGenMat);
            }

            // Lightning scheduling & multi-flicker envelope
            _nextLightningTimer -= dt;
            if (_nextLightningTimer <= 0f && _flashElapsed < 0f)
                TriggerLightningNow(Random.value < 0.55f);

            float flashNorm = 0f;
            if (_flashElapsed >= 0f)
            {
                _flashElapsed += dt;
                float u = _flashElapsed / Mathf.Max(_flashDuration, 0.01f);
                if (u >= 1f)
                {
                    _flashElapsed = -1f;
                    SetBoltVisible(false);
                    if (lightningLight != null)
                    {
                        lightningLight.intensity = 0f;
                        lightningLight.enabled = false;
                    }
                    if (sunLight != null)
                        sunLight.intensity = baseOvercastLux;
                }
                else
                {
                    // Realistic 3-peak stepped lightning flicker envelope
                    float p1 = Mathf.Exp(-Mathf.Pow((u - 0.10f) / 0.06f, 2f));
                    float p2 = 0.85f * Mathf.Exp(-Mathf.Pow((u - 0.36f) / 0.08f, 2f));
                    float p3 = 0.45f * Mathf.Exp(-Mathf.Pow((u - 0.68f) / 0.11f, 2f));
                    flashNorm = Mathf.Clamp01(Mathf.Max(p1, Mathf.Max(p2, p3)));

                    if (lightningLight != null)
                    {
                        lightningLight.enabled = true;
                        lightningLight.intensity = _flashPeakLux * flashNorm;
                    }
                    if (sunLight != null)
                        sunLight.intensity = baseOvercastLux + (_flashPeakLux * 0.25f * flashNorm);

                    if (_boltMat != null)
                    {
                        float e = Mathf.Lerp(0.15f, 1.0f, flashNorm);
                        Color hdr = new Color(4.5f * e, 5.8f * e, 9.0f * e, Mathf.Clamp01(flashNorm * 1.4f));
                        if (_boltMat.HasProperty("_UnlitColor")) _boltMat.SetColor("_UnlitColor", hdr);
                        else _boltMat.color = hdr;
                    }
                    SetBoltVisible(flashNorm > 0.18f);
                }
            }

            // Delayed thunderclap playback + optional DualSense rumble
            for (int i = _pendingThunders.Count - 1; i >= 0; i--)
            {
                if (Time.time >= _pendingThunders[i].TriggerTime)
                {
                    var th = _pendingThunders[i];
                    _pendingThunders.RemoveAt(i);
                    PlayThunder(th.CloseStrike, th.Strength);
                }
            }

            // Subtle flickering on storm-damaged practical lamps
            if (flickeringLamps != null && _baseLampIntensities != null)
            {
                float t = Time.time + _flickerSeed;
                for (int i = 0; i < flickeringLamps.Length; i++)
                {
                    var lp = flickeringLamps[i];
                    if (lp == null || !lp.enabled) continue;
                    // Capture base intensity lazily when a lamp starts powered OFF (e.g. generator-controlled Facility_EmergencyRed)
                    if (_baseLampIntensities[i] <= 0.01f)
                    {
                        if (lp.intensity > 1f) _baseLampIntensities[i] = lp.intensity;
                        else continue;
                    }
                    float noise = Mathf.PerlinNoise(t * (1.2f + i * 0.45f), i * 13.7f);
                    float drop = Mathf.Lerp(0.86f, 1.04f, noise);
                    if (flashNorm > 0.55f && i == 0) drop *= 0.78f; // gentle power dip on close strike
                    lp.intensity = _baseLampIntensities[i] * drop;
                }
            }
        }

        private void PlayThunder(bool closeStrike, float strength)
        {
            if (_thunderSource != null)
            {
                var clip = closeStrike ? _closeThunderClip : _distantThunderClip;
                if (clip != null)
                {
                    _thunderSource.pitch = Random.Range(0.90f, 1.08f);
                    _thunderSource.PlayOneShot(clip, thunderVolume * strength);
                }
            }

            if (enableDualSenseThunder && _dualSense != null)
            {
                float low = closeStrike ? 0.72f * strength : 0.28f * strength;
                float high = closeStrike ? 0.42f * strength : 0.12f * strength;
                float dur = closeStrike ? 0.55f : 0.45f;
                _dualSense.TriggerRumblePulse(low, high, dur);
            }
        }

        private void CachePuddleBounds()
        {
            var list = new List<Bounds>(16);
            var rends = FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include);
            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r != null && r.name.StartsWith("WetPuddle_"))
                    list.Add(r.bounds);
            }
            _puddleBounds = list.ToArray();
        }

        private void InitRippleNormalPipeline()
        {
            if (puddleMaterial != null && !_origPuddleSaved)
            {
                _origPuddleNormalMap = puddleMaterial.HasProperty("_NormalMap") ? puddleMaterial.GetTexture("_NormalMap") : null;
                _origPuddleNormalScale = puddleMaterial.HasProperty("_NormalScale") ? puddleMaterial.GetFloat("_NormalScale") : 0.1f;
                _origPuddleNormalTiling = puddleMaterial.HasProperty("_NormalMap") ? puddleMaterial.GetTextureScale("_NormalMap") : Vector2.one;
                _origPuddleNormalOffset = puddleMaterial.HasProperty("_NormalMap") ? puddleMaterial.GetTextureOffset("_NormalMap") : Vector2.zero;
                _origPuddleSaved = true;
            }

            Material tmpl = Resources.Load<Material>("LostTemple_RuntimeMats/Mat_RainRippleGen");
            if (tmpl != null)
            {
                _rippleGenMat = new Material(tmpl);
            }
            else
            {
                Shader sh = Shader.Find("Hidden/LostTemple/RainRippleNormalGen");
                if (sh != null) _rippleGenMat = new Material(sh);
            }

            if (_rippleGenMat == null) return;

            _rippleNormalRT = new RenderTexture(512, 512, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                name = "Storm_RainRippleNormalRT",
                useMipMap = true,
                autoGenerateMips = true,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                wrapMode = TextureWrapMode.Repeat
            };
            _rippleNormalRT.Create();

            _rippleGenMat.SetFloat("_RippleTime", Time.time);
            _rippleGenMat.SetFloat("_RippleStrength", 1.0f);
            UnityEngine.Graphics.Blit(null, _rippleNormalRT, _rippleGenMat);
        }

        private void ApplyPuddleRippleTexture(bool stormOn)
        {
            if (puddleMaterial == null || !_origPuddleSaved) return;
            if (stormOn && _rippleNormalRT != null)
            {
                if (puddleMaterial.HasProperty("_NormalMap"))
                {
                    puddleMaterial.SetTexture("_NormalMap", _rippleNormalRT);
                    puddleMaterial.SetTextureScale("_NormalMap", new Vector2(1.35f, 1.35f));
                    puddleMaterial.SetTextureOffset("_NormalMap", Vector2.zero);
                }
                if (puddleMaterial.HasProperty("_NormalScale"))
                    puddleMaterial.SetFloat("_NormalScale", 1.25f);
            }
            else
            {
                if (puddleMaterial.HasProperty("_NormalMap"))
                {
                    puddleMaterial.SetTexture("_NormalMap", _origPuddleNormalMap);
                    puddleMaterial.SetTextureScale("_NormalMap", _origPuddleNormalTiling);
                    puddleMaterial.SetTextureOffset("_NormalMap", _origPuddleNormalOffset);
                }
                if (puddleMaterial.HasProperty("_NormalScale"))
                    puddleMaterial.SetFloat("_NormalScale", _origPuddleNormalScale);
            }
        }

        private void EmitSurfaceRipplesAndSplashes(Vector3 camPos, Vector3 camFwd, float dt)
        {
            if (_splashPS == null) return;

            // Delicate translucent micro-mist splashes directly on nearby puddles (up to 45/s)
            if (_puddleBounds != null && _puddleBounds.Length > 0)
            {
                _nearbyPuddleIdx.Clear();
                for (int i = 0; i < _puddleBounds.Length; i++)
                {
                    Vector3 c = _puddleBounds[i].center;
                    float dx = c.x - camPos.x;
                    float dz = c.z - camPos.z;
                    if (dx * dx + dz * dz <= 26f * 26f)
                        _nearbyPuddleIdx.Add(i);
                }

                if (_nearbyPuddleIdx.Count > 0)
                {
                    _puddleRippleAcc += dt * 45f;
                    int emits = Mathf.Min((int)_puddleRippleAcc, 4);
                    _puddleRippleAcc -= emits;

                    for (int e = 0; e < emits; e++)
                    {
                        Bounds b = _puddleBounds[_nearbyPuddleIdx[Random.Range(0, _nearbyPuddleIdx.Count)]];
                        float insetX = b.extents.x * 0.88f;
                        float insetZ = b.extents.z * 0.88f;
                        Vector3 pos = new Vector3(
                            b.center.x + Random.Range(-insetX, insetX),
                            b.max.y + 0.015f,
                            b.center.z + Random.Range(-insetZ, insetZ));

                        var sp = new ParticleSystem.EmitParams
                        {
                            position = pos,
                            velocity = new Vector3(Random.Range(-0.28f, 0.28f), Random.Range(0.55f, 1.25f), Random.Range(-0.28f, 0.28f)),
                            startSize = Random.Range(0.025f, 0.055f),
                            startLifetime = Random.Range(0.12f, 0.22f),
                            startColor = new Color(0.82f, 0.90f, 0.98f, Random.Range(0.20f, 0.34f))
                        };
                        _splashPS.Emit(sp, 1);
                    }
                }
            }

            // Delicate raycasted ground / road / roof micro-mist impacts (up to 40/s)
            _groundImpactAcc += dt * 40f;
            int gEmits = Mathf.Min((int)_groundImpactAcc, 4);
            _groundImpactAcc -= gEmits;

            Vector3 flatFwd = new Vector3(camFwd.x, 0f, camFwd.z);
            if (flatFwd.sqrMagnitude > 0.001f) flatFwd.Normalize();
            else flatFwd = Vector3.forward;

            for (int e = 0; e < gEmits; e++)
            {
                Vector2 rnd = Random.insideUnitCircle * 14f;
                Vector3 sample = camPos + flatFwd * 4.0f + new Vector3(rnd.x, 12f, rnd.y);
                if (Physics.Raycast(sample, Vector3.down, out RaycastHit hit, 28f, ~0, QueryTriggerInteraction.Ignore))
                {
                    var sp = new ParticleSystem.EmitParams
                    {
                        position = hit.point + hit.normal * 0.015f,
                        velocity = hit.normal * Random.Range(0.45f, 1.15f) + new Vector3(Random.Range(-0.22f, 0.22f), 0f, Random.Range(-0.22f, 0.22f)),
                        startSize = Random.Range(0.025f, 0.050f),
                        startLifetime = Random.Range(0.11f, 0.19f),
                        startColor = new Color(0.80f, 0.88f, 0.96f, Random.Range(0.16f, 0.28f))
                    };
                    _splashPS.Emit(sp, 1);
                }
            }
        }

        private void CreateRainSystems()
        {
            _rainMat = CreateTransparentUnlitMaterial(_rainTex, new Color(0.76f, 0.84f, 0.92f, 0.20f), true);
            _splashMat = CreateTransparentUnlitMaterial(_softCircleTex, new Color(0.82f, 0.90f, 0.98f, 0.30f), true);
            _mistMat = CreateTransparentUnlitMaterial(_softCircleTex, new Color(0.62f, 0.70f, 0.76f, 0.085f), false);

            // 1. Photorealistic Fine Slanted Rain Streaks (reaches & collides with terrain, roofs, car & props)
            var rainGo = new GameObject("Storm_HeavyRain");
            rainGo.transform.SetParent(transform, false);
            _rainRoot = rainGo.transform;
            _rainPS = rainGo.AddComponent<ParticleSystem>();
            var rm = _rainPS.main;
            rm.maxParticles = 1600;
            rm.startLifetime = new ParticleSystem.MinMaxCurve(1.15f, 1.45f);
            rm.startSpeed = 0f;
            rm.startSize = new ParticleSystem.MinMaxCurve(0.015f, 0.028f);
            rm.startColor = new Color(0.76f, 0.84f, 0.92f, 0.22f);
            rm.simulationSpace = ParticleSystemSimulationSpace.World;
            rm.prewarm = true;

            var re = _rainPS.emission;
            re.rateOverTime = 1100f;

            var rs = _rainPS.shape;
            rs.shapeType = ParticleSystemShapeType.Box;
            rs.scale = new Vector3(28f, 6f, 28f);

            var rv = _rainPS.velocityOverLifetime;
            rv.enabled = true;
            rv.x = new ParticleSystem.MinMaxCurve(-4.4f, -3.0f);
            rv.y = new ParticleSystem.MinMaxCurve(-22.5f, -18.5f);
            rv.z = new ParticleSystem.MinMaxCurve(-2.6f, -1.5f);

            var rcol = _rainPS.collision;
            rcol.enabled = true;
            rcol.type = ParticleSystemCollisionType.World;
            rcol.mode = ParticleSystemCollisionMode.Collision3D;
            rcol.quality = ParticleSystemCollisionQuality.Medium;
            rcol.lifetimeLoss = 1.0f;
            rcol.bounce = 0f;
            rcol.dampen = 1f;
            rcol.collidesWith = ~0;

            var rr = rainGo.GetComponent<ParticleSystemRenderer>();
            rr.renderMode = ParticleSystemRenderMode.Stretch;
            rr.lengthScale = 4.4f;
            rr.velocityScale = 0.030f;
            rr.sharedMaterial = _rainMat;
            rr.shadowCastingMode = ShadowCastingMode.Off;
            rr.receiveShadows = false;

            // 2. Subtle Translucent Micro-Mist Splash Pops
            var spGo = new GameObject("Storm_GroundSplashes");
            spGo.transform.SetParent(transform, false);
            _splashRoot = spGo.transform;
            _splashPS = spGo.AddComponent<ParticleSystem>();
            var sm = _splashPS.main;
            sm.maxParticles = 320;
            sm.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.22f);
            sm.startSpeed = 0f;
            sm.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.055f);
            sm.gravityModifier = 1.25f;
            sm.startColor = new Color(0.82f, 0.90f, 0.98f, 0.30f);
            sm.simulationSpace = ParticleSystemSimulationSpace.World;
            sm.prewarm = false;

            var se = _splashPS.emission;
            se.rateOverTime = 0f;

            var scol = _splashPS.colorOverLifetime;
            scol.enabled = true;
            var sgrad = new Gradient();
            sgrad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.75f, 0.18f), new GradientAlphaKey(0f, 1f) });
            scol.color = sgrad;

            var sr = spGo.GetComponent<ParticleSystemRenderer>();
            sr.sharedMaterial = _splashMat;
            sr.shadowCastingMode = ShadowCastingMode.Off;
            sr.receiveShadows = false;

            // 3. Drifting Translucent Rain Mist
            var mGo = new GameObject("Storm_WindMist");
            mGo.transform.SetParent(transform, false);
            _mistRoot = mGo.transform;
            _mistPS = mGo.AddComponent<ParticleSystem>();
            var mm = _mistPS.main;
            mm.maxParticles = 55;
            mm.startLifetime = new ParticleSystem.MinMaxCurve(4.5f, 7.5f);
            mm.startSpeed = 0f;
            mm.startSize = new ParticleSystem.MinMaxCurve(4.5f, 9.0f);
            mm.startColor = new Color(0.62f, 0.70f, 0.76f, 0.085f);
            mm.simulationSpace = ParticleSystemSimulationSpace.World;
            mm.prewarm = true;

            var me = _mistPS.emission;
            me.rateOverTime = 10f;

            var ms = _mistPS.shape;
            ms.shapeType = ParticleSystemShapeType.Box;
            ms.scale = new Vector3(44f, 6f, 44f);

            var mv = _mistPS.velocityOverLifetime;
            mv.enabled = true;
            mv.x = new ParticleSystem.MinMaxCurve(-2.2f, -1.2f);
            mv.y = new ParticleSystem.MinMaxCurve(-0.15f, 0.2f);
            mv.z = new ParticleSystem.MinMaxCurve(-1.4f, -0.6f);

            var mcol = _mistPS.colorOverLifetime;
            mcol.enabled = true;
            var mgrad = new Gradient();
            mgrad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.65f, 0.35f), new GradientAlphaKey(0.55f, 0.7f), new GradientAlphaKey(0f, 1f) });
            mcol.color = mgrad;

            var mr = mGo.GetComponent<ParticleSystemRenderer>();
            mr.sharedMaterial = _mistMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private void CreateLightningBoltRenderers()
        {
            _boltMat = CreateTransparentUnlitMaterial(_softCircleTex, new Color(4.5f, 5.8f, 9.0f, 1.0f), true);
            _boltMat.mainTexture = null;

            _boltMain = CreateBoltLine("LightningBolt_Main", 0.52f, 0.14f);
            _boltBranchA = CreateBoltLine("LightningBolt_BranchA", 0.28f, 0.06f);
            _boltBranchB = CreateBoltLine("LightningBolt_BranchB", 0.22f, 0.05f);
            SetBoltVisible(false);
        }

        private LineRenderer CreateBoltLine(string objName, float startW, float endW)
        {
            var go = new GameObject(objName);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.startWidth = startW;
            lr.endWidth = endW;
            lr.numCapVertices = 2;
            lr.numCornerVertices = 2;
            lr.sharedMaterial = _boltMat;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            return lr;
        }

        private void SetBoltVisible(bool visible)
        {
            if (_boltMain != null) _boltMain.enabled = visible;
            if (_boltBranchA != null) _boltBranchA.enabled = visible;
            if (_boltBranchB != null) _boltBranchB.enabled = visible;
        }

        private void BuildAndPositionBolt(bool closeStrike)
        {
            if (_boltMain == null) return;

            Vector3 camPos = _cachedCam != null ? _cachedCam.transform.position : new Vector3(-34f, 4f, -34f);
            Vector3 fwd = _cachedCam != null ? _cachedCam.transform.forward : new Vector3(0.7f, 0f, 0.7f);
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = new Vector3(0.707f, 0f, 0.707f);
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

            float dist = closeStrike ? Random.Range(72f, 92f) : Random.Range(95f, 120f);
            float lateral = Random.Range(-32f, 32f);
            Vector3 baseGround = camPos + fwd * dist + right * lateral;
            Vector3 top = new Vector3(baseGround.x + Random.Range(-10f, 10f), 78f, baseGround.z + Random.Range(-10f, 10f));
            Vector3 bottom = new Vector3(baseGround.x, 8f, baseGround.z);

            var mainPts = GenerateJaggedPath(top, bottom, 14, 4.2f);
            _boltMain.positionCount = mainPts.Length;
            _boltMain.SetPositions(mainPts);

            int b1Start = Mathf.Clamp(mainPts.Length / 3, 2, mainPts.Length - 3);
            Vector3 b1End = mainPts[b1Start] + right * Random.Range(10f, 20f) + Vector3.down * Random.Range(18f, 30f);
            var b1Pts = GenerateJaggedPath(mainPts[b1Start], b1End, 7, 2.2f);
            _boltBranchA.positionCount = b1Pts.Length;
            _boltBranchA.SetPositions(b1Pts);

            int b2Start = Mathf.Clamp((mainPts.Length * 2) / 3, 3, mainPts.Length - 2);
            Vector3 b2End = mainPts[b2Start] - right * Random.Range(8f, 16f) + Vector3.down * Random.Range(14f, 24f);
            var b2Pts = GenerateJaggedPath(mainPts[b2Start], b2End, 6, 1.8f);
            _boltBranchB.positionCount = b2Pts.Length;
            _boltBranchB.SetPositions(b2Pts);
        }

        private static Vector3[] GenerateJaggedPath(Vector3 start, Vector3 end, int segments, float jitter)
        {
            var pts = new Vector3[segments + 1];
            pts[0] = start;
            pts[segments] = end;
            for (int i = 1; i < segments; i++)
            {
                float t = i / (float)segments;
                Vector3 p = Vector3.Lerp(start, end, t);
                float env = Mathf.Sin(t * Mathf.PI);
                p.x += Random.Range(-jitter, jitter) * env;
                p.z += Random.Range(-jitter, jitter) * env;
                pts[i] = p;
            }
            return pts;
        }

        private void CreateStormAudio()
        {
            _rainSource = gameObject.AddComponent<AudioSource>();
            _rainSource.loop = true;
            _rainSource.spatialBlend = 0f;
            _rainSource.volume = rainVolume;
            _rainSource.clip = CreateRainClip();
            _rainSource.Play();

            _windSource = gameObject.AddComponent<AudioSource>();
            _windSource.loop = true;
            _windSource.spatialBlend = 0f;
            _windSource.volume = windVolume;
            _windSource.clip = CreateStormWindClip();
            _windSource.Play();

            _thunderSource = gameObject.AddComponent<AudioSource>();
            _thunderSource.loop = false;
            _thunderSource.spatialBlend = 0f;
            _thunderSource.volume = thunderVolume;

            _closeThunderClip = CreateThunderClip("Storm_CloseThunder", 4.6f, true, 404);
            _distantThunderClip = CreateThunderClip("Storm_DistantThunder", 5.2f, false, 909);
        }

        private static AudioClip CreateRainClip()
        {
            const int sr = 22050;
            int len = sr * 6;
            float[] data = new float[len];
            var rng = new System.Random(2027);
            float lp = 0f;
            float hp = 0f;
            for (int i = 0; i < len; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * 0.24f;
                hp = lp - (hp * 0.88f + lp * 0.12f);
                // Subtle patter droplets
                float drop = rng.NextDouble() < 0.0025 ? (float)(rng.NextDouble() * 0.55) : 0f;
                float t = (float)i / len;
                float swell = 0.88f + 0.12f * Mathf.Sin(t * Mathf.PI * 2f);
                data[i] = Mathf.Clamp((lp * 0.55f + hp * 0.45f + drop) * swell * 0.72f, -1f, 1f);
            }
            var clip = AudioClip.Create("Ambience_HeavyRain", len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateStormWindClip()
        {
            const int sr = 22050;
            int len = sr * 6;
            float[] data = new float[len];
            var rng = new System.Random(515);
            float lp1 = 0f;
            float lp2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp1 += (white - lp1) * 0.025f;
                lp2 += (lp1 - lp2) * 0.06f;
                float t = (float)i / len;
                float howl = 0.55f + 0.45f * Mathf.Sin(t * Mathf.PI * 2f) * Mathf.Sin(t * Mathf.PI * 4f + 0.8f);
                data[i] = Mathf.Clamp((lp1 * 0.9f + lp2 * 1.4f) * howl * 1.15f, -1f, 1f);
            }
            var clip = AudioClip.Create("Ambience_StormWind", len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateThunderClip(string name, float duration, bool closeCrack, int seed)
        {
            const int sr = 22050;
            int len = (int)(sr * duration);
            float[] data = new float[len];
            var rng = new System.Random(seed);
            float lp = 0f;
            float sub = 0f;
            float filterRate = closeCrack ? 0.09f : 0.035f;

            for (int i = 0; i < len; i++)
            {
                float t = i / (float)len;
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * (closeCrack && t < 0.08f ? 0.36f : filterRate);
                sub += (lp - sub) * 0.015f;

                float attack = Mathf.Clamp01(t / (closeCrack ? 0.008f : 0.07f));
                float decay = Mathf.Exp(-t * (closeCrack ? 1.15f : 0.85f));
                float rumbleMod = 0.65f + 0.35f * Mathf.Sin(t * 24f) + 0.20f * Mathf.Sin(t * 53f + 1.2f);
                float crack = closeCrack && t < 0.14f ? white * Mathf.Exp(-t * 24f) * 0.55f : 0f;
                data[i] = Mathf.Clamp((lp * 0.7f + sub * 1.9f) * attack * decay * rumbleMod + crack, -1f, 1f);
            }
            var clip = AudioClip.Create(name, len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static Texture2D CreateRainStreakTexture()
        {
            const int w = 16;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = y / (float)(h - 1);
                float vert = Mathf.Sin(ny * Mathf.PI);
                for (int x = 0; x < w; x++)
                {
                    float nx = (x / (float)(w - 1)) * 2f - 1f;
                    float horiz = Mathf.Clamp01(1f - nx * nx);
                    float a = vert * vert * horiz * horiz;
                    pixels[y * w + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateSoftCircleTexture()
        {
            const int sz = 64;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y / (float)(sz - 1)) * 2f - 1f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x / (float)(sz - 1)) * 2f - 1f;
                    float r2 = nx * nx + ny * ny;
                    float a = r2 >= 1f ? 0f : Mathf.Pow(1f - r2, 2.2f);
                    pixels[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static Material CreateTransparentUnlitMaterial(Texture2D tex, Color color, bool additive)
        {
            string templatePath = additive
                ? "LostTemple_RuntimeMats/Mat_HDRPUnlit_TransAdd"
                : "LostTemple_RuntimeMats/Mat_HDRPUnlit_TransAlpha";
            Material template = Resources.Load<Material>(templatePath);
            if (template != null)
            {
                var cloned = new Material(template);
                if (cloned.HasProperty("_UnlitColorMap") && tex != null)
                    cloned.SetTexture("_UnlitColorMap", tex);
                if (cloned.HasProperty("_UnlitColor"))
                    cloned.SetColor("_UnlitColor", color);
                else
                    cloned.color = color;
                return cloned;
            }

            Shader sh = Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default");
            var mat = new Material(sh);
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.SetOverrideTag("RenderType", "Transparent");

            if (mat.HasProperty("_UnlitColorMap") && tex != null)
                mat.SetTexture("_UnlitColorMap", tex);
            if (mat.HasProperty("_UnlitColor"))
                mat.SetColor("_UnlitColor", color);
            else
                mat.color = color;

            if (mat.HasProperty("_SurfaceType"))
                mat.SetFloat("_SurfaceType", 1f);
            if (mat.HasProperty("_BlendMode"))
                mat.SetFloat("_BlendMode", additive ? 1f : 0f);
            if (mat.HasProperty("_AlphaCutoffEnable"))
                mat.SetFloat("_AlphaCutoffEnable", 0f);
            if (mat.HasProperty("_ZWrite"))
                mat.SetFloat("_ZWrite", 0f);
            if (mat.HasProperty("_SrcBlend"))
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend"))
                mat.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (mat.HasProperty("_AlphaSrcBlend"))
                mat.SetFloat("_AlphaSrcBlend", (float)BlendMode.SrcAlpha);
            if (mat.HasProperty("_AlphaDstBlend"))
                mat.SetFloat("_AlphaDstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
            if (mat.HasProperty("_DoubleSidedEnable"))
                mat.SetFloat("_DoubleSidedEnable", 1f);

            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            if (additive)
            {
                mat.EnableKeyword("_BLENDMODE_ADD");
                mat.DisableKeyword("_BLENDMODE_ALPHA");
            }
            else
            {
                mat.EnableKeyword("_BLENDMODE_ALPHA");
                mat.DisableKeyword("_BLENDMODE_ADD");
            }
            mat.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
            return mat;
        }
    }
}
