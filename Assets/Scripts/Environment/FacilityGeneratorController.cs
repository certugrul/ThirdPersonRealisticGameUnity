using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Environment
{
    /// <summary>
    /// The Last of Us Part II–style interactive diesel generator & power restoration system.
    /// - Research Facility starts completely dark (lights disabled, facility emissives blackened).
    /// - A sagging heavy-duty power cable visually guides the player from the facility to the generator.
    /// - Press E (Keyboard) or Triangle / Square (DualSense) near the generator to pull the starter cord (3 pulls to ignite).
    /// - Includes chassis shake, exhaust smoke puffs, breaker sparks, procedural 3D diesel audio,
    ///   DualSense haptic feedback, sequential ballast-flicker power cascade, and minimalist Turkish HUD.
    /// </summary>
    [DisallowMultipleComponent]
    public class FacilityGeneratorController : MonoBehaviour
    {
        private struct EmissiveTarget
        {
            public Renderer Renderer;
            public int SubmeshIndex;
        }

        [Header("Scene References")]
        [SerializeField] private Transform facilityRoot;
        [SerializeField] private Transform electricPanelTransform;
        [SerializeField] private Light[] facilityLights;
        [SerializeField] private float[] facilityLightBaseIntensities;

        [Header("Generator Settings")]
        [SerializeField] private bool startPoweredOn = false;
        [SerializeField] private float interactRadius = 3.2f;
        [SerializeField] private int pullsRequired = 3;
        [SerializeField] private float crankCooldown = 1.15f;

        [Header("Audio")]
        [SerializeField] [Range(0f, 1f)] private float audioVolume = 0.85f;
        [SerializeField] private bool enableDualSenseHaptics = true;

        public bool IsPoweredOn => _isPoweredOn;
        public int CurrentPullCount => _currentPulls;
        public bool IsMiniGameActive => _miniGameActive;
        public float NeedleAngle => _needleAngle;
        public float TargetCenterAngle => _targetCenterAngle;
        public float TargetHalfWidth => _targetHalfWidth;

        private static readonly float[] PullSpeeds = { 225f, 260f, 295f };
        private static readonly float[] PullHalfWidths = { 28f, 23f, 19f };

        private bool _isPoweredOn;
        private bool _isCranking;
        private bool _isCascading;
        private bool _miniGameActive;
        private int _currentPulls;
        private float _needleAngle;
        private float _targetCenterAngle = 140f;
        private float _targetHalfWidth = 28f;
        private float _miniGamePauseTimer;
        private float _feedbackTimer;
        private float _hudShakeTimer;
        private Color _feedbackColor = Color.white;
        private float _playerDistance = 999f;
        private float _shakeIntensity;
        private float _toastTimer;
        private string _toastText = "";

        private Vector3 _baseLocalPos;
        private Quaternion _baseLocalRot;
        private Bounds _genBounds;

        private Transform _playerTransform;
        private LostTemple.Player.DualSenseController _dualSense;
        private WorldInteractMarker _interactMarker;
        private GeneratorPullAnimDriver _pullDriver;

        private readonly List<EmissiveTarget> _emissiveTargets = new List<EmissiveTarget>();
        private MaterialPropertyBlock _emissiveOffBlock;

        // Runtime visuals (flush side control panel, recessed LED, recoil starter drum, T-handle & braided cord)
        private static readonly Vector3 PanelBoxLocalPos = new Vector3(1.10f, 1.02f, -0.18f);
        private static readonly Vector3 PanelLedLocalPos = new Vector3(1.132f, 1.07f, -0.22f);
        private static readonly Vector3 DrumLocalPos = new Vector3(1.11f, 0.78f, 0.12f);
        private static readonly Vector3 HandleRestLocalPos = new Vector3(1.175f, 0.78f, 0.12f);
        private static readonly Vector3 PipeTipLocalPos = new Vector3(-0.29f, 2.18f, 0.0f);

        private GameObject _beaconBulb;
        private Light _beaconLight;
        private Material _beaconMat;
        private Material _panelBoxMat;
        private Material _cordMat;
        private Transform _pullHandle;
        private LineRenderer _cordLine;
        private LineRenderer _cableLine;
        private Material _cableMat;
        private ParticleSystem _exhaustPS;
        private Material _smokeMat;
        private ParticleSystem _sparkPS;
        private Material _sparkMat;
        private Texture2D _softTex;

        // Procedural 3D spatial audio
        private AudioSource _sfxSource;
        private AudioSource _engineLoopSource;
        private AudioSource _breakerSource;
        private AudioClip _pullFailClip;
        private AudioClip _pullStartClip;
        private AudioClip _dieselLoopClip;
        private AudioClip _breakerClunkClip;

        // GUI styles & procedural anti-aliased circular mini-game textures
        private GUIStyle _pillStyle;
        private GUIStyle _keyBadgeStyle;
        private GUIStyle _toastStyle;
        private GUIStyle _centerBadgeStyle;
        private GUIStyle _subLabelStyle;
        private Texture2D _pillBgTex;
        private Texture2D _keyBgTex;
        private Texture2D _ringBaseTex;
        private Texture2D[] _ringArcTexs;
        private Texture2D _ringNeedleTex;
        private Texture2D _dotTex;

        private Coroutine _cascadeRoutine;
        private Coroutine _crankRoutine;

        private void Awake()
        {
            _baseLocalPos = transform.localPosition;
            _baseLocalRot = transform.localRotation;

            // Fit BoxCollider tightly to solid generator housing (excludes tall thin muffler pipe Y=1.45..2.20 so player never walks on air!)
            var bc = GetComponent<BoxCollider>();
            if (bc != null)
            {
                bc.center = new Vector3(0f, 0.68f, 0f);
                bc.size = new Vector3(2.14f, 1.36f, 1.08f);
            }

            // Compute combined renderer bounds in world space for exact anchor placement
            var rends = GetComponentsInChildren<Renderer>();
            if (rends.Length > 0)
            {
                _genBounds = rends[0].bounds;
                for (int i = 1; i < rends.Length; i++)
                    _genBounds.Encapsulate(rends[i].bounds);
            }
            else
            {
                _genBounds = new Bounds(transform.position + Vector3.up * 0.9f, new Vector3(1.8f, 1.8f, 1.8f));
            }

            // Cache base light intensities if not already serialized by scene builder
            if (facilityLights != null && (facilityLightBaseIntensities == null || facilityLightBaseIntensities.Length != facilityLights.Length))
            {
                facilityLightBaseIntensities = new float[facilityLights.Length];
                for (int i = 0; i < facilityLights.Length; i++)
                    facilityLightBaseIntensities[i] = facilityLights[i] != null ? facilityLights[i].intensity : 0f;
            }

            _emissiveOffBlock = new MaterialPropertyBlock();
            _emissiveOffBlock.SetColor("_EmissiveColor", Color.black);
            _emissiveOffBlock.SetColor("_EmissiveColorLDR", Color.black);
            _emissiveOffBlock.SetFloat("_EmissiveIntensity", 0f);

            CacheFacilityEmissiveTargets();
            ApplyPowerStateImmediate(startPoweredOn);
        }

        private void Start()
        {
            _dualSense = FindAnyObjectByType<LostTemple.Player.DualSenseController>();
            LocatePlayer();

            _softTex = CreateSoftCircleTexture();
            CreateMiniGameTextures();
            CreateStatusBeacon();
            CreateStarterPullCord();

            _interactMarker = GetComponent<WorldInteractMarker>() ?? gameObject.AddComponent<WorldInteractMarker>();
            _interactMarker.UseCustomAnchor = true;
            _interactMarker.WorldAnchor = transform.TransformPoint(new Vector3(1.14f, 0.92f, 0.0f));
            _interactMarker.AwarenessRadius = 12.5f;
            _interactMarker.InteractRadius = interactRadius;
            _interactMarker.KeyText = "E / △";
            _interactMarker.PromptLabel = _isPoweredOn ? "Jeneratörü Kapat" : "Jeneratörü Çalıştır";
            CreateGuidingPowerCable();
            CreateExhaustAndSparks();
            CreateSpatialAudio();

            UpdateBeaconVisual(_isPoweredOn);
            if (_isPoweredOn)
                StartEngineLoopAudio(1f);
        }

        private void OnDestroy()
        {
            if (_beaconMat != null) Destroy(_beaconMat);
            if (_panelBoxMat != null) Destroy(_panelBoxMat);
            if (_cordMat != null) Destroy(_cordMat);
            if (_cableMat != null) Destroy(_cableMat);
            if (_smokeMat != null) Destroy(_smokeMat);
            if (_sparkMat != null) Destroy(_sparkMat);
            if (_softTex != null) Destroy(_softTex);
            if (_pillBgTex != null) Destroy(_pillBgTex);
            if (_keyBgTex != null) Destroy(_keyBgTex);
            if (_ringBaseTex != null) Destroy(_ringBaseTex);
            if (_ringNeedleTex != null) Destroy(_ringNeedleTex);
            if (_dotTex != null) Destroy(_dotTex);
            if (_ringArcTexs != null)
                foreach (var t in _ringArcTexs) if (t != null) Destroy(t);
            if (_pullFailClip != null) Destroy(_pullFailClip);
            if (_pullStartClip != null) Destroy(_pullStartClip);
            if (_dieselLoopClip != null) Destroy(_dieselLoopClip);
            if (_breakerClunkClip != null) Destroy(_breakerClunkClip);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (_playerTransform == null)
                LocatePlayer();

            if (_playerTransform != null)
            {
                Vector3 a = _playerTransform.position;
                Vector3 b = _genBounds.center;
                a.y = 0f;
                b.y = 0f;
                _playerDistance = Vector3.Distance(a, b);
            }
            else
            {
                _playerDistance = 999f;
            }

            if (_toastTimer > 0f)
                _toastTimer -= dt;
            if (_feedbackTimer > 0f)
                _feedbackTimer = Mathf.Max(0f, _feedbackTimer - dt);
            if (_hudShakeTimer > 0f)
                _hudShakeTimer = Mathf.Max(0f, _hudShakeTimer - dt);

            // Keep interact marker synced to the control-panel face
            if (_interactMarker != null)
            {
                _interactMarker.WorldAnchor = transform.TransformPoint(new Vector3(1.14f, 0.92f, 0.0f));
                _interactMarker.IsHidden = _miniGameActive || _isCascading;
                _interactMarker.PromptLabel = _isPoweredOn ? "Jeneratörü Kapat" : "Jeneratörü Çalıştır";
            }

            // Advance circular timing needle while mini-game is open
            if (_miniGameActive && !_isCascading)
            {
                if (_miniGamePauseTimer > 0f)
                {
                    _miniGamePauseTimer -= dt;
                    if (_miniGamePauseTimer <= 0f)
                    {
                        _miniGamePauseTimer = 0f;
                        int stage = Mathf.Clamp(_currentPulls, 0, PullHalfWidths.Length - 1);
                        _targetHalfWidth = PullHalfWidths[stage];
                        PickNextTargetAngle();
                    }
                }
                else
                {
                    int stage = Mathf.Clamp(_currentPulls, 0, PullSpeeds.Length - 1);
                    _needleAngle = Mathf.Repeat(_needleAngle + PullSpeeds[stage] * dt, 360f);
                }

                // Cancel input (Escape / Circle)
                bool cancelPressed = (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                                  || (Gamepad.current != null && Gamepad.current.buttonEast.wasPressedThisFrame);
                if (cancelPressed)
                {
                    _miniGameActive = false;
                    _miniGamePauseTimer = 0f;
                    _pullDriver?.EndInteraction();
                }
            }

            // Player interaction input (E / Triangle / Square; Space also attempts pull while ring is active)
            if ((_playerDistance <= interactRadius || _miniGameActive) && !_isCascading)
            {
                bool pressed = false;
                if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
                    pressed = true;
                if (!pressed && _miniGameActive && Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                    pressed = true;
                if (!pressed && Gamepad.current != null &&
                    (Gamepad.current.buttonNorth.wasPressedThisFrame || Gamepad.current.buttonWest.wasPressedThisFrame))
                    pressed = true;

                if (pressed)
                    TriggerInteract();
            }

            // Subtle control-panel LED pulse when OFF (guides player to the starter panel cleanly)
            if (!_isPoweredOn && _beaconLight != null && _beaconMat != null)
            {
                float pulse = 0.40f + 0.60f * (0.5f + 0.5f * Mathf.Sin(Time.time * 2.8f));
                _beaconLight.intensity = 38f * pulse;
                Color hdr = new Color(3.2f * pulse, 0.85f * pulse, 0.14f * pulse, 1f);
                SetUnlitColor(_beaconMat, hdr);
            }

            // Subtle running vibration or decaying crank shake
            if (_shakeIntensity > 0.0001f || _isPoweredOn)
            {
                float baseVib = _isPoweredOn ? 0.0028f : 0f;
                float amp = Mathf.Max(_shakeIntensity, baseVib);
                float t = Time.time * 42f;
                Vector3 jitter = new Vector3(
                    Mathf.Sin(t * 1.13f) * amp,
                    Mathf.Sin(t * 1.71f + 0.8f) * amp * 0.65f,
                    Mathf.Cos(t * 1.37f) * amp);
                transform.localPosition = _baseLocalPos + jitter;
                transform.localRotation = _baseLocalRot * Quaternion.Euler(
                    Mathf.Sin(t * 0.9f) * amp * 18f, 0f, Mathf.Cos(t * 1.2f) * amp * 22f);

                _shakeIntensity = Mathf.MoveTowards(_shakeIntensity, 0f, dt * 0.045f);
            }
            else if (transform.localPosition != _baseLocalPos)
            {
                transform.localPosition = _baseLocalPos;
                transform.localRotation = _baseLocalRot;
            }
        }

        /// <summary>
        /// Public interaction trigger — opens the TLOU2 circular timing mini-game, evaluates Hit/Miss pulls,
        /// or shuts the generator down when already running.
        /// </summary>
        public void TriggerInteract()
        {
            if (_isCascading) return;

            if (_isPoweredOn)
            {
                ShutdownGenerator();
                return;
            }

            if (!_miniGameActive)
            {
                StartMiniGame();
                return;
            }

            if (_miniGamePauseTimer > 0f) return;
            EvaluateTimingPull();
        }

        /// <summary>
        /// Helper for deterministic automated verification tests.
        /// </summary>
        public void SetNeedleToTargetForTest(float offsetDeg = 0f)
        {
            _miniGamePauseTimer = 0f;
            _needleAngle = Mathf.Repeat(_targetCenterAngle + offsetDeg, 360f);
        }

        private void StartMiniGame()
        {
            _miniGameActive = true;
            _miniGamePauseTimer = 0f;
            int stage = Mathf.Clamp(_currentPulls, 0, PullHalfWidths.Length - 1);
            _targetHalfWidth = PullHalfWidths[stage];
            _targetCenterAngle = Random.Range(110f, 250f);
            _needleAngle = Mathf.Repeat(_targetCenterAngle + 180f, 360f);

            // Attach & engage Humanoid crouch + starter-cord IK driver on Player
            if (_playerTransform == null) LocatePlayer();
            if (_playerTransform != null)
            {
                if (_pullDriver == null)
                    _pullDriver = _playerTransform.GetComponent<GeneratorPullAnimDriver>() ?? _playerTransform.gameObject.AddComponent<GeneratorPullAnimDriver>();
                _pullDriver.BeginInteraction(transform, _pullHandle, DrumLocalPos, HandleRestLocalPos, _cordLine);
            }
        }

        private void PickNextTargetAngle()
        {
            float candidate = _targetCenterAngle;
            for (int tries = 0; tries < 10; tries++)
            {
                candidate = Random.Range(0f, 360f);
                if (Mathf.Abs(Mathf.DeltaAngle(_needleAngle, candidate)) >= 110f)
                    break;
            }
            _targetCenterAngle = candidate;
        }

        private void EvaluateTimingPull()
        {
            float delta = Mathf.Abs(Mathf.DeltaAngle(_needleAngle, _targetCenterAngle));
            bool hit = delta <= _targetHalfWidth;

            if (hit)
            {
                _currentPulls++;
                _feedbackColor = new Color(0.32f, 1.0f, 0.56f, 1f);
                _feedbackTimer = 0.35f;
                _shakeIntensity = 0.018f;

                if (_exhaustPS != null)
                    _exhaustPS.Emit(16);

                if (enableDualSenseHaptics && _dualSense != null)
                    _dualSense.TriggerRumblePulse(0.55f, 0.80f, 0.22f);

                if (_currentPulls >= pullsRequired)
                {
                    _pullDriver?.TriggerPullMotion(true);
                    _miniGameActive = false;
                    _miniGamePauseTimer = 0f;
                    if (_crankRoutine != null) StopCoroutine(_crankRoutine);
                    _crankRoutine = StartCoroutine(IgnitionSequence());
                }
                else
                {
                    _pullDriver?.TriggerPullMotion(false);
                    if (_sfxSource != null && _pullFailClip != null)
                        _sfxSource.PlayOneShot(_pullFailClip, audioVolume * 0.92f);
                    _miniGamePauseTimer = 0.55f;
                }
            }
            else
            {
                _pullDriver?.TriggerPullMotion(false);
                _feedbackColor = new Color(1.0f, 0.28f, 0.22f, 1f);
                _feedbackTimer = 0.45f;
                _hudShakeTimer = 0.32f;
                _shakeIntensity = 0.014f;

                if (_exhaustPS != null)
                    _exhaustPS.Emit(12);

                if (_sfxSource != null && _pullFailClip != null)
                    _sfxSource.PlayOneShot(_pullFailClip, audioVolume);

                if (enableDualSenseHaptics && _dualSense != null)
                    _dualSense.TriggerRumblePulse(0.60f, 0.20f, 0.32f);

                _miniGamePauseTimer = 0.55f;
            }
        }

        private IEnumerator IgnitionSequence()
        {
            _isCranking = true;
            _isCascading = true;
            _shakeIntensity = 0.024f;

            if (_exhaustPS != null)
            {
                _exhaustPS.Emit(24);
                var em = _exhaustPS.emission;
                em.rateOverTime = 14f;
            }

            if (_sfxSource != null && _pullStartClip != null)
                _sfxSource.PlayOneShot(_pullStartClip, audioVolume);

            if (enableDualSenseHaptics && _dualSense != null)
                _dualSense.TriggerRumblePulse(0.95f, 0.65f, 0.75f);

            yield return new WaitForSeconds(0.55f);
            _isPoweredOn = true;
            _isCranking = false;
            _currentPulls = 0;
            UpdateBeaconVisual(true);
            StartEngineLoopAudio(0.85f);

            if (_cascadeRoutine != null) StopCoroutine(_cascadeRoutine);
            _cascadeRoutine = StartCoroutine(PowerUpCascade());
            _crankRoutine = null;
        }

        private IEnumerator PowerUpCascade()
        {
            // t+0.35s: Main breaker relay slams closed + sparks at electric panel
            yield return new WaitForSeconds(0.35f);
            if (_breakerSource != null && _breakerClunkClip != null)
                _breakerSource.PlayOneShot(_breakerClunkClip, audioVolume * 0.95f);
            if (_sparkPS != null)
                _sparkPS.Emit(32);

            // Categorize facility lights
            var lobbyLights = new List<int>();
            var rowLights = new List<int>();
            var floodLights = new List<int>();
            var emergencyLights = new List<int>();
            var canopyLights = new List<int>();

            if (facilityLights != null)
            {
                for (int i = 0; i < facilityLights.Length; i++)
                {
                    var l = facilityLights[i];
                    if (l == null) continue;
                    string n = l.name;
                    if (n.Contains("LobbyLight") || n.Contains("UpperWindowGlow")) lobbyLights.Add(i);
                    else if (n.Contains("RowSpot")) rowLights.Add(i);
                    else if (n.Contains("FloodSpot")) floodLights.Add(i);
                    else if (n.Contains("Emergency")) emergencyLights.Add(i);
                    else canopyLights.Add(i);
                }
            }

            // t+0.55s: Lobby lights & facility emissives stutter-flicker 3x (fluorescent ballast warm-up) then lock ON
            yield return new WaitForSeconds(0.20f);
            for (int f = 0; f < 3; f++)
            {
                SetLightGroup(lobbyLights, true, f == 0 ? 0.45f : 0.85f);
                SetFacilityEmissives(true);
                yield return new WaitForSeconds(0.08f);
                SetLightGroup(lobbyLights, false, 0f);
                SetFacilityEmissives(false);
                yield return new WaitForSeconds(f == 1 ? 0.14f : 0.07f);
            }
            SetLightGroup(lobbyLights, true, 1f);
            SetFacilityEmissives(true);

            // t+1.10s: Entrance canopy & 4 vertical row shafts snap ON sequentially
            yield return new WaitForSeconds(0.18f);
            SetLightGroup(canopyLights, true, 1f);
            rowLights.Sort((a, b) => string.CompareOrdinal(facilityLights[a].name, facilityLights[b].name));
            foreach (int idx in rowLights)
            {
                SetSingleLight(idx, true, 1f);
                yield return new WaitForSeconds(0.18f);
            }

            // t+1.95s: Main floodlights warm up smoothly over 0.65s + emergency red beacon turns ON
            SetLightGroup(emergencyLights, true, 1f);
            foreach (int idx in floodLights)
                SetSingleLight(idx, true, 0f);

            float warmElapsed = 0f;
            const float warmDur = 0.65f;
            while (warmElapsed < warmDur)
            {
                warmElapsed += Time.deltaTime;
                float u = Mathf.SmoothStep(0f, 1f, warmElapsed / warmDur);
                foreach (int idx in floodLights)
                    SetSingleLight(idx, true, u);
                yield return null;
            }
            foreach (int idx in floodLights)
                SetSingleLight(idx, true, 1f);

            ShowToast("TESİS ELEKTRİĞİ AÇILDI");
            _isCascading = false;
            _cascadeRoutine = null;
        }

        private void ShutdownGenerator()
        {
            if (_cascadeRoutine != null) { StopCoroutine(_cascadeRoutine); _cascadeRoutine = null; }
            _isPoweredOn = false;
            _isCascading = false;
            _currentPulls = 0;

            if (_engineLoopSource != null && _engineLoopSource.isPlaying)
                _engineLoopSource.Stop();

            if (_breakerSource != null && _breakerClunkClip != null)
                _breakerSource.PlayOneShot(_breakerClunkClip, audioVolume * 0.7f);

            if (_exhaustPS != null)
            {
                var em = _exhaustPS.emission;
                em.rateOverTime = 0f;
            }

            ApplyPowerStateImmediate(false);
            UpdateBeaconVisual(false);
            ShowToast("TESİS ELEKTRİĞİ KAPATILDI");

            if (enableDualSenseHaptics && _dualSense != null)
                _dualSense.TriggerRumblePulse(0.35f, 0.25f, 0.30f);
        }

        private void ApplyPowerStateImmediate(bool on)
        {
            _isPoweredOn = on;
            if (facilityLights != null)
            {
                for (int i = 0; i < facilityLights.Length; i++)
                    SetSingleLight(i, on, on ? 1f : 0f);
            }
            SetFacilityEmissives(on);
        }

        private void SetLightGroup(List<int> indices, bool enabled, float multiplier)
        {
            foreach (int idx in indices)
                SetSingleLight(idx, enabled, multiplier);
        }

        private void SetSingleLight(int idx, bool enabled, float multiplier)
        {
            if (facilityLights == null || idx < 0 || idx >= facilityLights.Length) return;
            var l = facilityLights[idx];
            if (l == null) return;
            float baseInt = (facilityLightBaseIntensities != null && idx < facilityLightBaseIntensities.Length)
                ? facilityLightBaseIntensities[idx]
                : l.intensity;
            l.enabled = enabled;
            l.intensity = enabled ? baseInt * multiplier : 0f;
        }

        private void CacheFacilityEmissiveTargets()
        {
            _emissiveTargets.Clear();
            if (facilityRoot == null) return;
            var rends = facilityRoot.GetComponentsInChildren<Renderer>(true);
            foreach (var r in rends)
            {
                var mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null) continue;
                    if (m.name.Contains("Mat_FluorescentEmissive") || m.name.Contains("Mat_AccessLED"))
                    {
                        _emissiveTargets.Add(new EmissiveTarget { Renderer = r, SubmeshIndex = i });
                    }
                }
            }
        }

        private void SetFacilityEmissives(bool on)
        {
            foreach (var t in _emissiveTargets)
            {
                if (t.Renderer == null) continue;
                if (on)
                    t.Renderer.SetPropertyBlock(null, t.SubmeshIndex);
                else
                    t.Renderer.SetPropertyBlock(_emissiveOffBlock, t.SubmeshIndex);
            }
        }

        private void LocatePlayer()
        {
            var p = GameObject.Find("Player");
            if (p == null)
            {
                var cc = FindFirstObjectByType<CharacterController>();
                if (cc != null) p = cc.gameObject;
            }
            _playerTransform = p != null ? p.transform : null;
        }

        private void ShowToast(string msg)
        {
            _toastText = msg;
            _toastTimer = 3.0f;
        }

        // === VISUALS: Status Beacon, Guiding Power Cable, Exhaust Smoke & Sparks ===

        private void CreateStatusBeacon()
        {
            Shader lit = Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            _panelBoxMat = new Material(lit);
            if (_panelBoxMat.HasProperty("_BaseColor")) _panelBoxMat.SetColor("_BaseColor", new Color(0.11f, 0.12f, 0.13f));
            if (_panelBoxMat.HasProperty("_Metallic")) _panelBoxMat.SetFloat("_Metallic", 0.55f);
            if (_panelBoxMat.HasProperty("_Smoothness")) _panelBoxMat.SetFloat("_Smoothness", 0.42f);

            // Flush side electrical control box on player-facing local +X wall
            var panelBox = GameObject.CreatePrimitive(PrimitiveType.Cube);
            panelBox.name = "Generator_ControlPanel";
            panelBox.transform.SetParent(transform, false);
            panelBox.transform.localPosition = PanelBoxLocalPos;
            panelBox.transform.localScale = new Vector3(0.055f, 0.24f, 0.30f);
            Destroy(panelBox.GetComponent<Collider>());
            panelBox.GetComponent<MeshRenderer>().sharedMaterial = _panelBoxMat;

            // Recessed 3.2cm status indicator LED mounted flush on the control box face
            _beaconBulb = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _beaconBulb.name = "Generator_PanelLED";
            _beaconBulb.transform.SetParent(transform, false);
            _beaconBulb.transform.localPosition = PanelLedLocalPos;
            _beaconBulb.transform.localScale = new Vector3(0.022f, 0.036f, 0.036f);
            Destroy(_beaconBulb.GetComponent<Collider>());

            _beaconMat = CreateUnlitMaterial(null, new Color(3.2f, 0.85f, 0.14f, 1f), false);
            var mr = _beaconBulb.GetComponent<MeshRenderer>();
            mr.sharedMaterial = _beaconMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;

            // Subtle local panel light illuminating ONLY the control box & starter handle
            var lGo = new GameObject("Generator_PanelLight");
            lGo.transform.SetParent(transform, false);
            lGo.transform.localPosition = PanelLedLocalPos + new Vector3(0.09f, 0.0f, 0.04f);
            _beaconLight = lGo.AddComponent<Light>();
            _beaconLight.type = LightType.Point;
            _beaconLight.lightUnit = LightUnit.Lumen;
            _beaconLight.intensity = 38f;
            _beaconLight.range = 1.9f;
            _beaconLight.color = new Color(1.0f, 0.42f, 0.10f);
            _beaconLight.shadows = LightShadows.None;
            var hd = lGo.AddComponent<HDAdditionalLightData>();
            hd.affectsVolumetric = true;
            hd.volumetricDimmer = 0.25f;
        }

        private void CreateStarterPullCord()
        {
            Shader lit = Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            if (_panelBoxMat == null)
            {
                _panelBoxMat = new Material(lit);
                if (_panelBoxMat.HasProperty("_BaseColor")) _panelBoxMat.SetColor("_BaseColor", new Color(0.11f, 0.12f, 0.13f));
            }
            _cordMat = new Material(lit);
            if (_cordMat.HasProperty("_BaseColor")) _cordMat.SetColor("_BaseColor", new Color(0.28f, 0.26f, 0.22f));
            if (_cordMat.HasProperty("_Smoothness")) _cordMat.SetFloat("_Smoothness", 0.22f);

            // Recoil starter drum housing mounted flush on the generator side face
            var drum = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            drum.name = "Generator_RecoilDrum";
            drum.transform.SetParent(transform, false);
            drum.transform.localPosition = DrumLocalPos;
            drum.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
            drum.transform.localScale = new Vector3(0.18f, 0.032f, 0.18f);
            Destroy(drum.GetComponent<Collider>());
            drum.GetComponent<MeshRenderer>().sharedMaterial = _panelBoxMat;

            // Physical black T-handle gripped by the player's right hand during pulls
            var handle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            handle.name = "Generator_PullHandle";
            handle.transform.SetParent(transform, false);
            handle.transform.localPosition = HandleRestLocalPos;
            handle.transform.localScale = new Vector3(0.035f, 0.032f, 0.145f);
            Destroy(handle.GetComponent<Collider>());
            handle.GetComponent<MeshRenderer>().sharedMaterial = _panelBoxMat;
            _pullHandle = handle.transform;

            // Braided starter cord stretching taut between recoil drum & T-handle
            var cordGo = new GameObject("Generator_StarterCord");
            cordGo.transform.SetParent(transform, false);
            _cordLine = cordGo.AddComponent<LineRenderer>();
            _cordLine.useWorldSpace = true;
            _cordLine.startWidth = 0.012f;
            _cordLine.endWidth = 0.012f;
            _cordLine.numCapVertices = 2;
            _cordLine.positionCount = 2;
            _cordLine.SetPosition(0, transform.TransformPoint(DrumLocalPos));
            _cordLine.SetPosition(1, transform.TransformPoint(HandleRestLocalPos));
            _cordLine.sharedMaterial = _cordMat;
            _cordLine.shadowCastingMode = ShadowCastingMode.Off;
        }

        private void UpdateBeaconVisual(bool on)
        {
            if (_beaconLight != null)
            {
                _beaconLight.color = on ? new Color(0.22f, 1.0f, 0.38f) : new Color(1.0f, 0.42f, 0.10f);
                _beaconLight.range = on ? 2.4f : 1.9f;
                _beaconLight.intensity = on ? 75f : 38f;
            }
            if (_beaconMat != null)
            {
                SetUnlitColor(_beaconMat, on ? new Color(0.4f, 3.8f, 0.8f, 1f) : new Color(3.2f, 0.85f, 0.14f, 1f));
            }
        }

        private void CreateGuidingPowerCable()
        {
            var cableGo = new GameObject("Generator_PowerCable");
            cableGo.transform.SetParent(transform, true);
            _cableLine = cableGo.AddComponent<LineRenderer>();
            _cableLine.useWorldSpace = true;
            _cableLine.startWidth = 0.085f;
            _cableLine.endWidth = 0.085f;
            _cableLine.numCapVertices = 3;
            _cableLine.numCornerVertices = 3;

            Shader lit = Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");
            _cableMat = new Material(lit);
            if (_cableMat.HasProperty("_BaseColor")) _cableMat.SetColor("_BaseColor", new Color(0.11f, 0.12f, 0.13f));
            if (_cableMat.HasProperty("_Smoothness")) _cableMat.SetFloat("_Smoothness", 0.58f);
            _cableLine.sharedMaterial = _cableMat;

            Vector3 pGen = new Vector3(_genBounds.center.x, _genBounds.min.y + 0.55f, _genBounds.center.z);
            Vector3 pPanel = electricPanelTransform != null
                ? electricPanelTransform.position + Vector3.up * 0.95f
                : pGen + new Vector3(-1.6f, 0.3f, -3.0f);
            Vector3 pWall = facilityRoot != null
                ? facilityRoot.position + facilityRoot.right * -12.3f + facilityRoot.forward * 2.4f + Vector3.up * 2.2f
                : pPanel + new Vector3(-4.0f, 1.0f, 3.0f);

            var pts = new List<Vector3>();
            AppendCatenary(pts, pGen, pPanel, 10, 0.42f);
            AppendCatenary(pts, pPanel, pWall, 14, 0.65f);
            _cableLine.positionCount = pts.Count;
            _cableLine.SetPositions(pts.ToArray());
        }

        private static void AppendCatenary(List<Vector3> dst, Vector3 a, Vector3 b, int segs, float sag)
        {
            int start = dst.Count == 0 ? 0 : 1;
            for (int i = start; i <= segs; i++)
            {
                float t = i / (float)segs;
                Vector3 p = Vector3.Lerp(a, b, t);
                p.y -= Mathf.Sin(t * Mathf.PI) * sag;
                dst.Add(p);
            }
        }

        private void CreateExhaustAndSparks()
        {
            // Exhaust smoke stack aligned precisely to the real muffler pipe tip (-0.29, 2.18, 0.0)
            _smokeMat = CreateUnlitMaterial(_softTex, new Color(0.46f, 0.50f, 0.54f, 0.24f), false, true);
            var exGo = new GameObject("Generator_ExhaustSmoke");
            exGo.transform.SetParent(transform, true);
            exGo.transform.position = transform.TransformPoint(PipeTipLocalPos);
            _exhaustPS = exGo.AddComponent<ParticleSystem>();
            var em = _exhaustPS.main;
            em.maxParticles = 90;
            em.startLifetime = new ParticleSystem.MinMaxCurve(1.4f, 2.4f);
            em.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 1.4f);
            em.startSize = new ParticleSystem.MinMaxCurve(0.22f, 0.58f);
            em.startColor = new Color(0.52f, 0.56f, 0.60f, 0.28f);
            em.simulationSpace = ParticleSystemSimulationSpace.World;
            var eRate = _exhaustPS.emission;
            eRate.rateOverTime = 0f;
            var eShape = _exhaustPS.shape;
            eShape.shapeType = ParticleSystemShapeType.Cone;
            eShape.angle = 16f;
            eShape.radius = 0.12f;
            exGo.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
            var eVel = _exhaustPS.velocityOverLifetime;
            eVel.enabled = true;
            eVel.x = new ParticleSystem.MinMaxCurve(-0.8f, -0.3f);
            eVel.y = new ParticleSystem.MinMaxCurve(0.15f, 0.35f);
            eVel.z = new ParticleSystem.MinMaxCurve(-0.6f, -0.2f);
            var eSize = _exhaustPS.sizeOverLifetime;
            eSize.enabled = true;
            eSize.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.45f), new Keyframe(1f, 2.2f)));
            var eCol = _exhaustPS.colorOverLifetime;
            eCol.enabled = true;
            var sg = new Gradient();
            sg.SetKeys(
                new[] { new GradientColorKey(new Color(0.28f, 0.30f, 0.32f), 0f), new GradientColorKey(new Color(0.45f, 0.48f, 0.50f), 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.65f, 0.18f), new GradientAlphaKey(0f, 1f) });
            eCol.color = sg;
            var er = exGo.GetComponent<ParticleSystemRenderer>();
            er.sharedMaterial = _smokeMat;
            er.shadowCastingMode = ShadowCastingMode.Off;

            // Electrical breaker spark burst at electric panel
            _sparkMat = CreateUnlitMaterial(_softTex, new Color(4.5f, 3.2f, 1.4f, 1.0f), true, true);
            var spGo = new GameObject("Panel_BreakerSparks");
            spGo.transform.SetParent(transform, true);
            spGo.transform.position = electricPanelTransform != null
                ? electricPanelTransform.position + Vector3.up * 1.15f
                : _genBounds.center + Vector3.up * 0.6f;
            _sparkPS = spGo.AddComponent<ParticleSystem>();
            var sm = _sparkPS.main;
            sm.maxParticles = 60;
            sm.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.42f);
            sm.startSpeed = new ParticleSystem.MinMaxCurve(1.8f, 4.4f);
            sm.startSize = new ParticleSystem.MinMaxCurve(0.05f, 0.12f);
            sm.gravityModifier = 1.6f;
            sm.simulationSpace = ParticleSystemSimulationSpace.World;
            var sRate = _sparkPS.emission;
            sRate.rateOverTime = 0f;
            var sShape = _sparkPS.shape;
            sShape.shapeType = ParticleSystemShapeType.Sphere;
            sShape.radius = 0.18f;
            var sr = spGo.GetComponent<ParticleSystemRenderer>();
            sr.sharedMaterial = _sparkMat;
            sr.shadowCastingMode = ShadowCastingMode.Off;
        }

        // === PROCEDURAL 3D SPATIAL AUDIO ===

        private void CreateSpatialAudio()
        {
            _sfxSource = gameObject.AddComponent<AudioSource>();
            _sfxSource.spatialBlend = 1f;
            _sfxSource.minDistance = 3f;
            _sfxSource.maxDistance = 35f;
            _sfxSource.rolloffMode = AudioRolloffMode.Logarithmic;
            _sfxSource.volume = audioVolume;

            _engineLoopSource = gameObject.AddComponent<AudioSource>();
            _engineLoopSource.spatialBlend = 1f;
            _engineLoopSource.minDistance = 3f;
            _engineLoopSource.maxDistance = 38f;
            _engineLoopSource.rolloffMode = AudioRolloffMode.Logarithmic;
            _engineLoopSource.loop = true;
            _engineLoopSource.volume = audioVolume * 0.65f;

            var panelAnchor = electricPanelTransform != null ? electricPanelTransform.gameObject : gameObject;
            _breakerSource = panelAnchor.GetComponent<AudioSource>();
            if (_breakerSource == null) _breakerSource = panelAnchor.AddComponent<AudioSource>();
            _breakerSource.spatialBlend = 1f;
            _breakerSource.minDistance = 4f;
            _breakerSource.maxDistance = 46f;
            _breakerSource.rolloffMode = AudioRolloffMode.Logarithmic;
            _breakerSource.volume = audioVolume;

            _pullFailClip = CreatePullCordFailClip();
            _pullStartClip = CreatePullCordStartClip();
            _dieselLoopClip = CreateDieselIdleLoopClip();
            _breakerClunkClip = CreateBreakerClunkClip();
            _engineLoopSource.clip = _dieselLoopClip;
        }

        private void StartEngineLoopAudio(float volScale)
        {
            if (_engineLoopSource == null || _dieselLoopClip == null) return;
            _engineLoopSource.volume = audioVolume * 0.65f * volScale;
            if (!_engineLoopSource.isPlaying)
                _engineLoopSource.Play();
        }

        private static AudioClip CreatePullCordFailClip()
        {
            const int sr = 22050;
            const float dur = 1.1f;
            int len = (int)(sr * dur);
            float[] data = new float[len];
            var rng = new System.Random(701);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)sr;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (n - lp) * 0.25f;

                float sample = 0f;
                // Cord rip zzzzzip (0..0.28s)
                if (t < 0.28f)
                {
                    float env = Mathf.Sin((t / 0.28f) * Mathf.PI);
                    float ratchet = 0.5f + 0.5f * Mathf.Sin(t * 280f);
                    sample += (n * 0.55f + lp * 0.45f) * env * ratchet * 0.65f;
                }
                // Compression cough-stall (0.28..0.95s)
                if (t > 0.26f && t < 0.96f)
                {
                    float ct = t - 0.26f;
                    float freq = Mathf.Lerp(58f, 22f, ct / 0.70f);
                    float chug = Mathf.Max(0f, Mathf.Sin(ct * freq * 0.45f));
                    float env = Mathf.Exp(-ct * 2.8f);
                    sample += (Mathf.Sin(ct * freq * Mathf.PI * 2f) * 0.65f + lp * 0.85f) * chug * env * 0.85f;
                }
                data[i] = Mathf.Clamp(sample, -1f, 1f);
            }
            var c = AudioClip.Create("Clip_PullCordFail", len, 1, sr, false);
            c.SetData(data, 0);
            return c;
        }

        private static AudioClip CreatePullCordStartClip()
        {
            const int sr = 22050;
            const float dur = 1.8f;
            int len = (int)(sr * dur);
            float[] data = new float[len];
            var rng = new System.Random(702);
            float lp = 0f;
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)sr;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (n - lp) * 0.18f;

                float sample = 0f;
                if (t < 0.24f)
                {
                    float env = Mathf.Sin((t / 0.24f) * Mathf.PI);
                    sample += n * env * (0.5f + 0.5f * Mathf.Sin(t * 320f)) * 0.65f;
                }
                else
                {
                    float rt = t - 0.24f;
                    float rpmHz = rt < 0.55f ? Mathf.Lerp(32f, 88f, rt / 0.55f) : Mathf.Lerp(88f, 54f, Mathf.Clamp01((rt - 0.55f) / 0.9f));
                    phase += (rpmHz / sr) * Mathf.PI * 2f;
                    float pulse = 0.55f + 0.45f * Mathf.Sin(phase * 0.5f);
                    float roar = Mathf.Sin(phase) * 0.55f + Mathf.Sin(phase * 2f) * 0.25f + lp * 0.55f;
                    float env = Mathf.Clamp01(rt / 0.12f);
                    sample += roar * pulse * env * 0.85f;
                }
                data[i] = Mathf.Clamp(sample, -1f, 1f);
            }
            var c = AudioClip.Create("Clip_PullCordStart", len, 1, sr, false);
            c.SetData(data, 0);
            return c;
        }

        private static AudioClip CreateDieselIdleLoopClip()
        {
            const int sr = 22050;
            const float dur = 3.0f;
            int len = (int)(sr * dur);
            float[] data = new float[len];
            var rng = new System.Random(703);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)sr;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (n - lp) * 0.08f;
                // Integer harmonic frequencies for perfectly seamless 3.0s loop
                float baseF = 48f;
                float stroke = 0.62f + 0.38f * Mathf.Sin(t * 16f * Mathf.PI * 2f);
                float tone = Mathf.Sin(t * baseF * Mathf.PI * 2f) * 0.48f
                           + Mathf.Sin(t * baseF * 2f * Mathf.PI * 2f) * 0.22f
                           + Mathf.Sin(t * baseF * 0.5f * Mathf.PI * 2f) * 0.32f;
                data[i] = Mathf.Clamp((tone + lp * 0.55f) * stroke * 0.62f, -1f, 1f);
            }
            var c = AudioClip.Create("Clip_DieselIdleLoop", len, 1, sr, false);
            c.SetData(data, 0);
            return c;
        }

        private static AudioClip CreateBreakerClunkClip()
        {
            const int sr = 22050;
            const float dur = 0.9f;
            int len = (int)(sr * dur);
            float[] data = new float[len];
            var rng = new System.Random(704);
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)sr;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                // Heavy metallic relay thud + electrical hum
                float thud = Mathf.Exp(-t * 28f) * (Mathf.Sin(t * 110f * Mathf.PI * 2f) * 0.65f + n * 0.75f);
                float clack2 = t > 0.09f ? Mathf.Exp(-(t - 0.09f) * 35f) * n * 0.55f : 0f;
                float hum = Mathf.Clamp01(t / 0.12f) * Mathf.Exp(-t * 1.4f) * Mathf.Sin(t * 100f * Mathf.PI * 2f) * 0.25f;
                data[i] = Mathf.Clamp((thud + clack2 + hum) * 0.9f, -1f, 1f);
            }
            var c = AudioClip.Create("Clip_BreakerClunk", len, 1, sr, false);
            c.SetData(data, 0);
            return c;
        }

        // === MINIMALIST TLOU2-STYLE CIRCULAR TIMING HUD ===

        private void OnGUI()
        {
            EnsureGuiStyles();

            if (_toastTimer > 0f)
            {
                float alpha = Mathf.Clamp01(Mathf.Min(_toastTimer, 0.5f) * 2f);
                var prev = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, alpha);
                float tw = 320f, th = 40f;
                Rect tr = new Rect((Screen.width - tw) * 0.5f, Screen.height * 0.16f, tw, th);
                GUI.Box(tr, _toastText, _toastStyle);
                GUI.color = prev;
            }

            if (_miniGameActive)
            {
                DrawCircularTimingHud();
            }
        }

        private void DrawCircularTimingHud()
        {
            if (_ringBaseTex == null || _ringNeedleTex == null || _ringArcTexs == null) return;

            const float sz = 188f;
            float shakeX = _hudShakeTimer > 0f ? Mathf.Sin(Time.time * 75f) * 9f * (_hudShakeTimer / 0.32f) : 0f;
            float cx = Screen.width * 0.5f + shakeX;
            float cy = Screen.height - 180f;
            Rect ringRect = new Rect(cx - sz * 0.5f, cy - sz * 0.5f, sz, sz);
            Vector2 pivot = new Vector2(cx, cy);

            Color oldColor = GUI.color;
            Color flashTint = _feedbackTimer > 0f
                ? Color.Lerp(Color.white, _feedbackColor, Mathf.Clamp01(_feedbackTimer * 3f))
                : Color.white;

            // 1. Base circular track
            GUI.color = _feedbackTimer > 0f ? Color.Lerp(new Color(1f, 1f, 1f, 0.92f), _feedbackColor, Mathf.Clamp01(_feedbackTimer * 2.2f)) : new Color(1f, 1f, 1f, 0.92f);
            GUI.DrawTexture(ringRect, _ringBaseTex);

            // 2. Rotated target sweet-spot arc (tightens across pulls 1 -> 2 -> 3)
            int stage = Mathf.Clamp(_currentPulls, 0, _ringArcTexs.Length - 1);
            var savedMatrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(_targetCenterAngle, pivot);
            GUI.color = _feedbackTimer > 0f ? flashTint : new Color(1.0f, 0.92f, 0.72f, 0.96f);
            GUI.DrawTexture(ringRect, _ringArcTexs[stage]);
            GUI.matrix = savedMatrix;

            // 3. Rotated sweeping needle
            GUIUtility.RotateAroundPivot(_needleAngle, pivot);
            GUI.color = flashTint;
            GUI.DrawTexture(ringRect, _ringNeedleTex);
            GUI.matrix = savedMatrix;
            GUI.color = oldColor;

            // 4. Center button badge & pull counter
            GUI.Box(new Rect(cx - 34f, cy - 22f, 68f, 26f), "E / △", _keyBadgeStyle);
            GUI.Label(new Rect(cx - 40f, cy + 7f, 80f, 22f), $"{Mathf.Min(_currentPulls, pullsRequired)} / {pullsRequired}", _centerBadgeStyle);

            // 5. Three pull progress pips below ring
            float pipY = cy + sz * 0.5f + 10f;
            float pipSz = 12f;
            float pipGap = 20f;
            float startX = cx - pipGap * (pullsRequired - 1) * 0.5f;
            for (int i = 0; i < pullsRequired; i++)
            {
                bool filled = i < _currentPulls;
                GUI.color = filled ? new Color(0.38f, 1.0f, 0.58f, 0.98f) : new Color(0.85f, 0.90f, 0.94f, 0.28f);
                GUI.DrawTexture(new Rect(startX + i * pipGap - pipSz * 0.5f, pipY, pipSz, pipSz), _dotTex);
            }
            GUI.color = oldColor;

            // 6. Subtle instruction strip beneath pips
            GUI.Box(new Rect(cx - 145f, pipY + 18f, 290f, 26f), "İpi Çek — Bölgeye Denk Getir  (ESC / ○ İptal)", _subLabelStyle);
        }

        private void EnsureGuiStyles()
        {
            if (_pillStyle != null) return;
            _pillBgTex = MakeSolidTex(new Color(0.06f, 0.08f, 0.10f, 0.80f));
            _keyBgTex = MakeSolidTex(new Color(0.92f, 0.94f, 0.95f, 0.95f));

            _pillStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _pillBgTex },
                border = new RectOffset(2, 2, 2, 2)
            };
            _keyBadgeStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _keyBgTex, textColor = new Color(0.07f, 0.09f, 0.11f, 1f) },
                alignment = TextAnchor.MiddleCenter,
                fontSize = 13,
                fontStyle = FontStyle.Bold
            };
            _toastStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _pillBgTex, textColor = new Color(0.75f, 0.98f, 0.82f, 1f) },
                alignment = TextAnchor.MiddleCenter,
                fontSize = 15,
                fontStyle = FontStyle.Bold
            };
            _centerBadgeStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.92f, 0.96f, 0.97f, 0.95f) }
            };
            _subLabelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _pillBgTex, textColor = new Color(0.86f, 0.91f, 0.93f, 0.92f) },
                alignment = TextAnchor.MiddleCenter,
                fontSize = 11,
                fontStyle = FontStyle.Bold
            };
        }

        private void CreateMiniGameTextures()
        {
            const int sz = 256;
            const float innerR = 0.68f;
            const float outerR = 0.88f;
            const float aa = 0.015f;

            // 1. Base circular track with subtle hairline rims
            _ringBaseTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            _ringBaseTex.wrapMode = TextureWrapMode.Clamp;
            var bp = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y / (float)(sz - 1)) * 2f - 1f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x / (float)(sz - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float track = SmoothBand(r, innerR, outerR, aa);
                    float outerRim = SmoothBand(r, outerR - 0.022f, outerR + 0.008f, 0.012f);
                    float innerRim = SmoothBand(r, innerR - 0.008f, innerR + 0.020f, 0.012f);
                    float rim = Mathf.Max(outerRim, innerRim);
                    float disc = SmoothStepEdge(innerR - 0.04f, r, aa) * 0.42f;

                    float a = Mathf.Clamp01(Mathf.Max(track * 0.72f, Mathf.Max(rim * 0.82f, disc)));
                    Color col = Color.Lerp(new Color(0.05f, 0.07f, 0.09f, 1f), new Color(0.84f, 0.90f, 0.92f, 1f), rim * 0.55f);
                    bp[y * sz + x] = new Color(col.r, col.g, col.b, a);
                }
            }
            _ringBaseTex.SetPixels(bp);
            _ringBaseTex.Apply();

            // 2. Three target sweet-spot arcs (centered at 12 o'clock / 0 deg)
            _ringArcTexs = new Texture2D[PullHalfWidths.Length];
            for (int k = 0; k < PullHalfWidths.Length; k++)
            {
                float hw = PullHalfWidths[k];
                var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
                tex.wrapMode = TextureWrapMode.Clamp;
                var ap = new Color[sz * sz];
                for (int y = 0; y < sz; y++)
                {
                    float ny = (y / (float)(sz - 1)) * 2f - 1f;
                    for (int x = 0; x < sz; x++)
                    {
                        float nx = (x / (float)(sz - 1)) * 2f - 1f;
                        float r = Mathf.Sqrt(nx * nx + ny * ny);
                        float ang = Mathf.Abs(Mathf.Atan2(nx, ny) * Mathf.Rad2Deg); // 0 deg at top (12 o'clock)
                        float band = SmoothBand(r, innerR + 0.01f, outerR - 0.01f, aa);
                        float glow = SmoothBand(r, innerR - 0.03f, outerR + 0.03f, 0.045f);
                        float arcMask = 1f - SmoothRange(hw - 1.5f, hw + 1.5f, ang);
                        float a = Mathf.Clamp01(Mathf.Max(band * 0.96f, glow * 0.42f) * arcMask);
                        ap[y * sz + x] = new Color(1f, 1f, 1f, a);
                    }
                }
                tex.SetPixels(ap);
                tex.Apply();
                _ringArcTexs[k] = tex;
            }

            // 3. Sweeping needle indicator bar + crisp outer dot at 12 o'clock (0 deg)
            _ringNeedleTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            _ringNeedleTex.wrapMode = TextureWrapMode.Clamp;
            var np = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y / (float)(sz - 1)) * 2f - 1f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x / (float)(sz - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float bar = 0f;
                    if (ny > 0f)
                    {
                        float radMask = SmoothBand(r, innerR - 0.055f, outerR + 0.065f, 0.014f);
                        float widthMask = 1f - SmoothRange(0.022f, 0.042f, Mathf.Abs(nx));
                        bar = radMask * widthMask;
                    }
                    // Small bright diamond/circle tip at outer edge
                    float dx = nx;
                    float dy = ny - (outerR + 0.065f);
                    float tip = 1f - SmoothRange(0.035f, 0.058f, Mathf.Sqrt(dx * dx + dy * dy));
                    float a = Mathf.Clamp01(Mathf.Max(bar, tip));
                    np[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }
            _ringNeedleTex.SetPixels(np);
            _ringNeedleTex.Apply();

            // 4. Crisp circular progress pip texture
            const int ds = 32;
            _dotTex = new Texture2D(ds, ds, TextureFormat.RGBA32, false);
            _dotTex.wrapMode = TextureWrapMode.Clamp;
            var dp = new Color[ds * ds];
            for (int y = 0; y < ds; y++)
            {
                float ny = (y / (float)(ds - 1)) * 2f - 1f;
                for (int x = 0; x < ds; x++)
                {
                    float nx = (x / (float)(ds - 1)) * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    dp[y * ds + x] = new Color(1f, 1f, 1f, 1f - SmoothRange(0.72f, 0.92f, d));
                }
            }
            _dotTex.SetPixels(dp);
            _dotTex.Apply();
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-4f));
            return t * t * (3f - 2f * t);
        }

        private static float SmoothBand(float val, float low, float high, float feather)
        {
            return SmoothRange(low - feather, low + feather, val) * (1f - SmoothRange(high - feather, high + feather, val));
        }

        private static float SmoothStepEdge(float edge, float val, float feather)
        {
            return 1f - SmoothRange(edge - feather, edge + feather, val);
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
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
                    float a = r2 >= 1f ? 0f : Mathf.Pow(1f - r2, 2.0f);
                    pixels[y * sz + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static void SetUnlitColor(Material m, Color c)
        {
            if (m.HasProperty("_UnlitColor")) m.SetColor("_UnlitColor", c);
            else m.color = c;
        }

        private static Material CreateUnlitMaterial(Texture2D tex, Color color, bool additive, bool transparent = false)
        {
            string templatePath = additive
                ? "LostTemple_RuntimeMats/Mat_HDRPUnlit_TransAdd"
                : (transparent ? "LostTemple_RuntimeMats/Mat_HDRPUnlit_TransAlpha" : "LostTemple_RuntimeMats/Mat_HDRPUnlit_Opaque");
            Material template = Resources.Load<Material>(templatePath);
            if (template != null)
            {
                var cloned = new Material(template);
                if (tex != null && cloned.HasProperty("_UnlitColorMap"))
                    cloned.SetTexture("_UnlitColorMap", tex);
                SetUnlitColor(cloned, color);
                return cloned;
            }

            Shader sh = Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default");
            var mat = new Material(sh);
            if (tex != null && mat.HasProperty("_UnlitColorMap"))
                mat.SetTexture("_UnlitColorMap", tex);
            SetUnlitColor(mat, color);

            if (transparent || additive)
            {
                mat.renderQueue = (int)RenderQueue.Transparent;
                mat.SetOverrideTag("RenderType", "Transparent");
                if (mat.HasProperty("_SurfaceType")) mat.SetFloat("_SurfaceType", 1f);
                if (mat.HasProperty("_BlendMode")) mat.SetFloat("_BlendMode", additive ? 1f : 0f);
                if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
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
            }
            return mat;
        }
    }
}
