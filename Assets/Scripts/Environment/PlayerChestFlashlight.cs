using LostTemple.Graphics;
using LostTemple.Player;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Environment
{
    /// <summary>
    /// The Last of Us–style chest-mounted tactical flashlight:
    /// - Mounts a compact right-angle military clip-on flashlight to UpperChest (mixamorig9:Spine2).
    /// - Toggleable via F (keyboard) or R3 (DualSense right stick click).
    /// - Dual-cone HDRP light setup: shadow-casting volumetric primary spot with a procedural tactical
    ///   cookie + soft wide peripheral spill spot (shadowless).
    /// - Smooth camera-aimed beam with subtle breathing/walk sway and clamped torso angle so it never
    ///   shines backwards through the player's body.
    /// - Procedural mechanical switch click audio, subtle DualSense haptic tick, and minimal corner HUD.
    /// </summary>
    [DefaultExecutionOrder(85)]
    [DisallowMultipleComponent]
    public class PlayerChestFlashlight : MonoBehaviour
    {
        [Header("Mount Settings (UpperChest Local Space)")]
        [SerializeField] private Vector3 chestLocalOffset = new Vector3(-0.085f, 0.025f, 0.138f);
        [SerializeField] private Vector3 chestLocalEuler = new Vector3(5f, 0f, 0f);
        [SerializeField] private float lensForwardClearance = 0.06f;

        [Header("Beam Settings")]
        [SerializeField] private bool startOn = false;
        [SerializeField] private float mainIntensityLumens = 8800f;
        [SerializeField] private float mainRange = 58f;
        [SerializeField] private float mainSpotAngle = 66f;
        [SerializeField] private float mainInnerSpotAngle = 36f;
        [SerializeField] private float mainColorTemp = 5400f;
        [SerializeField] private float volumetricDimmer = 1.55f;
        [SerializeField] private float spillIntensityLumens = 1250f;
        [SerializeField] private float spillRange = 22f;
        [SerializeField] private float spillSpotAngle = 106f;
        [Header("TLOU Mouse-Driven Aiming (Move + Forward Only)")]
        [SerializeField] private float maxYawFromChest = 75f;
        [SerializeField] private float frontCameraMaxAngle = 82f;
        [SerializeField] private float movingSpeedThreshold = 0.35f;
        [SerializeField] private float maxPitchAngle = 55f;
        [SerializeField] private float aimSmoothTime = 0.24f;
        [SerializeField] private float maxMouseLeadYaw = 3.5f;
        [SerializeField] private float maxMouseLeadPitch = 2.5f;
        [SerializeField] private float mouseLeadSensitivity = 0.035f;
        [SerializeField] private float stickLeadSensitivity = 1.0f;
        [SerializeField] private float leadDecaySpeed = 4.5f;
        [SerializeField] private float maxChestTwistYaw = 22f;
        [SerializeField] private float maxChestTwistPitch = 12f;
        [SerializeField] private float chestTwistSmoothTime = 0.18f;
        [SerializeField] private float maxMountSwivelYaw = 12f;
        [SerializeField] private float maxMountSwivelPitch = 10f;
        [SerializeField] private float twistFadeDuration = 0.25f;

        [Header("Feedback")]
        [SerializeField] [Range(0f, 1f)] private float clickVolume = 0.55f;
        [SerializeField] private bool enableDualSenseHaptics = true;

        public bool IsOn => _isOn;
        public Transform FlashlightRoot => _flashlightRoot;

        private bool _isOn;
        private Transform _playerTransform;
        private CharacterController _playerCC;
        private Transform _chestBone;
        private Vector3 _prevPlayerPos;
        private bool _hasPrevPos;
        private float _smoothedSpeed;
        private bool _isMoving;
        private bool _mouseControlActive;
        private Transform _flashlightRoot;
        private Transform _lensTransform;
        private Transform _aimPivot;
        private Light _mainSpot;
        private Light _spillSpot;
        private Camera _cachedCam;
        private DualSenseController _dualSense;
        private GraphicsSettingsUI _gfxUi;

        private Material _bodyMat;
        private Material _bezelMat;
        private Material _lensMat;
        private Texture2D _cookieTex;
        private AudioSource _audioSource;
        private AudioClip _clickOnClip;
        private AudioClip _clickOffClip;

        private Texture2D _hudBgTex;
        private Texture2D _hudDotTex;
        private GUIStyle _hudLabelStyle;
        private readonly RaycastHit[] _hitBuffer = new RaycastHit[12];
        private bool _mounted;

        private float _worldAimYaw;
        private float _worldAimPitch;
        private float _yawVelocity;
        private float _pitchVelocity;
        private float _mouseLeadYaw;
        private float _mouseLeadPitch;
        private float _twistWeight;
        private float _appliedTwistYaw;
        private float _appliedTwistPitch;
        private float _twistYawVel;
        private float _twistPitchVel;
        private bool _aimInitialized;

        private static readonly Color LensOnColor = new Color(5.5f, 4.8f, 3.6f, 1.0f);
        private static readonly Color LensOffColor = new Color(0.06f, 0.07f, 0.08f, 1.0f);

        private void Start()
        {
            _dualSense = FindAnyObjectByType<DualSenseController>();
            _gfxUi = FindAnyObjectByType<GraphicsSettingsUI>();
            CreateAudio();
            TryMount();
            SetFlashlightOn(startOn, false);
        }

        private void OnDestroy()
        {
            if (_bodyMat != null) Destroy(_bodyMat);
            if (_bezelMat != null) Destroy(_bezelMat);
            if (_lensMat != null) Destroy(_lensMat);
            if (_cookieTex != null) Destroy(_cookieTex);
            if (_clickOnClip != null) Destroy(_clickOnClip);
            if (_clickOffClip != null) Destroy(_clickOffClip);
            if (_hudBgTex != null) Destroy(_hudBgTex);
            if (_hudDotTex != null) Destroy(_hudDotTex);
            if (_aimPivot != null) Destroy(_aimPivot.gameObject);
            if (_flashlightRoot != null) Destroy(_flashlightRoot.gameObject);
        }

        private void Update()
        {
            if (!_mounted)
                TryMount();

            bool togglePressed = false;
            if (Keyboard.current != null && Keyboard.current.fKey.wasPressedThisFrame)
                togglePressed = true;
            if (Gamepad.current != null && Gamepad.current.rightStickButton.wasPressedThisFrame)
                togglePressed = true;

            if (togglePressed)
                SetFlashlightOn(!_isOn, true);

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // Smoothly fade additive upper-chest twist when toggling flashlight
            float targetWeight = _isOn ? 1f : 0f;
            _twistWeight = Mathf.MoveTowards(_twistWeight, targetWeight, dt / Mathf.Max(twistFadeDuration, 0.05f));

            // Sample direct mouse delta & DualSense right stick only when walking/running AND looking forward
            bool menuOpen = _gfxUi != null && _gfxUi.IsOpen;
            if (_mouseControlActive && !menuOpen)
            {
                if (Mouse.current != null && Cursor.lockState == CursorLockMode.Locked)
                {
                    Vector2 md = Mouse.current.delta.ReadValue();
                    _mouseLeadYaw += md.x * mouseLeadSensitivity;
                    _mouseLeadPitch -= md.y * mouseLeadSensitivity;
                }
                if (Gamepad.current != null)
                {
                    Vector2 rs = Gamepad.current.rightStick.ReadValue();
                    if (rs.sqrMagnitude > 0.02f)
                    {
                        _mouseLeadYaw += rs.x * stickLeadSensitivity * dt * 60f * 0.1f;
                        _mouseLeadPitch -= rs.y * stickLeadSensitivity * dt * 60f * 0.1f;
                    }
                }
            }

            float decay = Mathf.Exp(-leadDecaySpeed * dt);
            _mouseLeadYaw = Mathf.Clamp(_mouseLeadYaw * decay, -maxMouseLeadYaw, maxMouseLeadYaw);
            _mouseLeadPitch = Mathf.Clamp(_mouseLeadPitch * decay, -maxMouseLeadPitch, maxMouseLeadPitch);
        }

        private void LateUpdate()
        {
            if (!_mounted || _aimPivot == null || _lensTransform == null || _playerTransform == null)
                return;

            float dt = Time.deltaTime;
            if (_cachedCam == null) _cachedCam = Camera.main;

            Vector3 refFwd = _playerTransform.forward;
            refFwd.y = 0f;
            if (refFwd.sqrMagnitude < 0.001f) refFwd = Vector3.forward;
            refFwd.Normalize();
            float playerYaw = Mathf.Atan2(refFwd.x, refFwd.z) * Mathf.Rad2Deg;

            // Measure horizontal movement speed with small hysteresis to avoid idle/walk flicker
            float rawSpeed = 0f;
            if (_playerCC != null)
            {
                Vector3 v = _playerCC.velocity;
                v.y = 0f;
                rawSpeed = v.magnitude;
            }
            if (rawSpeed < 0.05f && _hasPrevPos && dt > 0.0001f)
            {
                Vector3 dp = _playerTransform.position - _prevPlayerPos;
                dp.y = 0f;
                rawSpeed = dp.magnitude / dt;
            }
            _prevPlayerPos = _playerTransform.position;
            _hasPrevPos = true;
            _smoothedSpeed = Mathf.Lerp(_smoothedSpeed, rawSpeed, 1f - Mathf.Exp(-12f * dt));
            _isMoving = _isMoving ? (_smoothedSpeed > movingSpeedThreshold * 0.62f) : (_smoothedSpeed > movingSpeedThreshold);

            // Check whether camera is looking in front of the player (<= 82°) — never turn flashlight behind back
            bool cameraInFront = true;
            if (_cachedCam != null)
            {
                Vector3 camFlat = _cachedCam.transform.forward;
                camFlat.y = 0f;
                if (camFlat.sqrMagnitude > 0.0001f)
                {
                    float camYaw = Mathf.Atan2(camFlat.x, camFlat.z) * Mathf.Rad2Deg;
                    cameraInFront = Mathf.Abs(Mathf.DeltaAngle(playerYaw, camYaw)) <= frontCameraMaxAngle;
                }
            }

            _mouseControlActive = _isOn && _isMoving && cameraInFront;

            if (!_aimInitialized)
            {
                _worldAimYaw = playerYaw;
                _worldAimPitch = 4f;
                _aimInitialized = true;
            }

            float targetWorldYaw = playerYaw;
            float targetWorldPitch = 4f;

            if (_mouseControlActive && _cachedCam != null)
            {
                Vector3 camPos = _cachedCam.transform.position;
                Vector3 camFwd = _cachedCam.transform.forward;
                Vector3 targetPoint = camPos + camFwd * 32f;
                Vector3 origin = _lensTransform.position + _lensTransform.forward * lensForwardClearance;

                int hitCount = Physics.RaycastNonAlloc(camPos, camFwd, _hitBuffer, 32f, ~0, QueryTriggerInteraction.Ignore);
                float bestDist = float.MaxValue;
                for (int i = 0; i < hitCount; i++)
                {
                    var h = _hitBuffer[i];
                    if (h.collider == null || h.distance < 1.2f) continue;
                    if (h.collider.transform.IsChildOf(_playerTransform)) continue;
                    if (h.distance < bestDist)
                    {
                        bestDist = h.distance;
                        targetPoint = h.point;
                    }
                }

                Vector3 toTarget = targetPoint - origin;
                Vector3 desiredDir = toTarget.sqrMagnitude > 0.01f ? toTarget.normalized : refFwd;

                // Aim in WORLD space within the forward cone so WASD stays smooth & beam never swings behind back
                Vector3 flatDesired = new Vector3(desiredDir.x, 0f, desiredDir.z);
                if (flatDesired.sqrMagnitude > 0.0001f)
                {
                    flatDesired.Normalize();
                    targetWorldYaw = Mathf.Atan2(flatDesired.x, flatDesired.z) * Mathf.Rad2Deg;
                    float relToChest = Mathf.DeltaAngle(playerYaw, targetWorldYaw);
                    if (Mathf.Abs(relToChest) > maxYawFromChest)
                        targetWorldYaw = playerYaw + Mathf.Sign(relToChest) * maxYawFromChest;
                }

                float rawPitch = -Mathf.Asin(Mathf.Clamp(desiredDir.y, -0.95f, 0.95f)) * Mathf.Rad2Deg;
                targetWorldPitch = Mathf.Clamp(rawPitch, -maxPitchAngle, maxPitchAngle);
            }

            // Heavy weighted inertial sweep (world-space SmoothDampAngle)
            _worldAimYaw = Mathf.SmoothDampAngle(_worldAimYaw, targetWorldYaw, ref _yawVelocity, aimSmoothTime, Mathf.Infinity, dt);
            _worldAimPitch = Mathf.SmoothDampAngle(_worldAimPitch, targetWorldPitch, ref _pitchVelocity, aimSmoothTime, Mathf.Infinity, dt);

            float relAimYaw = Mathf.DeltaAngle(playerYaw, _worldAimYaw);

            // Smooth additive upper-chest twist only while mouse-controlling forward on the move
            float desiredTwistYaw = (_mouseControlActive && _chestBone != null && _chestBone != _playerTransform)
                ? Mathf.Clamp(relAimYaw * 0.42f, -maxChestTwistYaw, maxChestTwistYaw) * _twistWeight
                : 0f;
            float desiredTwistPitch = (_mouseControlActive && _chestBone != null && _chestBone != _playerTransform)
                ? Mathf.Clamp(_worldAimPitch * 0.35f, -maxChestTwistPitch, maxChestTwistPitch) * _twistWeight
                : 0f;

            _appliedTwistYaw = Mathf.SmoothDamp(_appliedTwistYaw, desiredTwistYaw, ref _twistYawVel, chestTwistSmoothTime, Mathf.Infinity, dt);
            _appliedTwistPitch = Mathf.SmoothDamp(_appliedTwistPitch, desiredTwistPitch, ref _twistPitchVel, chestTwistSmoothTime, Mathf.Infinity, dt);

            if (_chestBone != null && _chestBone != _playerTransform && (Mathf.Abs(_appliedTwistYaw) > 0.01f || Mathf.Abs(_appliedTwistPitch) > 0.01f))
            {
                Vector3 twistRight = Quaternion.AngleAxis(_appliedTwistYaw, Vector3.up) * _playerTransform.right;
                _chestBone.rotation = Quaternion.AngleAxis(_appliedTwistPitch, twistRight)
                    * Quaternion.AngleAxis(_appliedTwistYaw, Vector3.up)
                    * _chestBone.rotation;
            }

            // Subtle gimbal swivel on the physical clip-on flashlight so bezel points along the beam
            if (_flashlightRoot != null)
            {
                float remYaw = Mathf.Clamp((relAimYaw + _mouseLeadYaw - _appliedTwistYaw) * 0.5f, -maxMountSwivelYaw, maxMountSwivelYaw) * _twistWeight;
                float remPitch = Mathf.Clamp((_worldAimPitch + _mouseLeadPitch - _appliedTwistPitch) * 0.5f, -maxMountSwivelPitch, maxMountSwivelPitch) * _twistWeight;
                _flashlightRoot.localRotation = Quaternion.Euler(chestLocalEuler) * Quaternion.Euler(remPitch, remYaw, 0f);
            }

            // Anchor aim pivot right in front of the twisted physical lens
            _aimPivot.position = _lensTransform.position + _lensTransform.forward * lensForwardClearance;

            if (!_isOn) return;

            // Subtle organic breathing sway + damped mouse-delta micro-lead, clamped strictly to front hemisphere
            float t = Time.time;
            float swayYaw = Mathf.Sin(t * 1.15f) * 0.45f + (Mathf.PerlinNoise(t * 0.45f, 2.3f) - 0.5f) * 0.65f;
            float swayPitch = Mathf.Sin(t * 1.65f + 0.7f) * 0.35f;

            float finalRelYaw = Mathf.Clamp(relAimYaw + _mouseLeadYaw + swayYaw, -maxYawFromChest, maxYawFromChest);
            float finalWorldYaw = playerYaw + finalRelYaw;
            float finalWorldPitch = Mathf.Clamp(_worldAimPitch + _mouseLeadPitch + swayPitch, -maxPitchAngle - 4f, maxPitchAngle + 4f);

            _aimPivot.rotation = Quaternion.Euler(finalWorldPitch, finalWorldYaw, 0f);
        }

        public void SetFlashlightOn(bool on, bool playFeedback = true)
        {
            bool wasOn = _isOn;
            _isOn = on;

            if (on && !wasOn && _playerTransform != null)
            {
                Vector3 fwd = _playerTransform.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                _worldAimYaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
                _worldAimPitch = 4f;
                _yawVelocity = 0f;
                _pitchVelocity = 0f;
                _aimInitialized = true;
            }

            if (_mainSpot != null) _mainSpot.enabled = on;
            if (_spillSpot != null) _spillSpot.enabled = on;
            if (_lensMat != null) SetUnlitColor(_lensMat, on ? LensOnColor : LensOffColor);

            if (playFeedback)
            {
                if (_audioSource != null)
                {
                    var clip = on ? _clickOnClip : _clickOffClip;
                    if (clip != null) _audioSource.PlayOneShot(clip, clickVolume);
                }
                if (enableDualSenseHaptics && _dualSense != null)
                    _dualSense.TriggerRumblePulse(0.16f, 0.32f, 0.055f);
            }
        }

        private void TryMount()
        {
            if (_mounted) return;

            var playerGo = GameObject.Find("Player");
            if (playerGo == null)
            {
                var cc = FindAnyObjectByType<CharacterController>();
                if (cc != null) playerGo = cc.gameObject;
            }
            if (playerGo == null) return;

            _playerTransform = playerGo.transform;
            _playerCC = playerGo.GetComponent<CharacterController>();
            _prevPlayerPos = _playerTransform.position;
            _hasPrevPos = true;
            var anim = playerGo.GetComponentInChildren<Animator>();
            if (anim != null && anim.isHuman)
            {
                _chestBone = anim.GetBoneTransform(HumanBodyBones.UpperChest);
                if (_chestBone == null)
                    _chestBone = anim.GetBoneTransform(HumanBodyBones.Chest);
            }
            if (_chestBone == null) _chestBone = _playerTransform;

            BuildFlashlightMaterials();
            BuildFlashlightModel();
            BuildLights();

            _mounted = true;
            SetFlashlightOn(_isOn, false);
        }

        private void BuildFlashlightMaterials()
        {
            Shader lit = Shader.Find("HDRP/Lit") ?? Shader.Find("Standard");

            _bodyMat = new Material(lit);
            if (_bodyMat.HasProperty("_BaseColor")) _bodyMat.SetColor("_BaseColor", new Color(0.12f, 0.13f, 0.14f));
            if (_bodyMat.HasProperty("_Metallic")) _bodyMat.SetFloat("_Metallic", 0.65f);
            if (_bodyMat.HasProperty("_Smoothness")) _bodyMat.SetFloat("_Smoothness", 0.38f);

            _bezelMat = new Material(lit);
            if (_bezelMat.HasProperty("_BaseColor")) _bezelMat.SetColor("_BaseColor", new Color(0.22f, 0.24f, 0.26f));
            if (_bezelMat.HasProperty("_Metallic")) _bezelMat.SetFloat("_Metallic", 0.85f);
            if (_bezelMat.HasProperty("_Smoothness")) _bezelMat.SetFloat("_Smoothness", 0.56f);

            Material unlitTemplate = Resources.Load<Material>("LostTemple_RuntimeMats/Mat_HDRPUnlit_Opaque");
            if (unlitTemplate != null)
                _lensMat = new Material(unlitTemplate);
            else
                _lensMat = new Material(Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default"));
            SetUnlitColor(_lensMat, LensOffColor);
        }

        private void BuildFlashlightModel()
        {
            var root = new GameObject("Player_ChestFlashlight");
            _flashlightRoot = root.transform;
            _flashlightRoot.SetParent(_chestBone, false);
            _flashlightRoot.localPosition = chestLocalOffset;
            _flashlightRoot.localRotation = Quaternion.Euler(chestLocalEuler);

            // Vertical matte gunmetal barrel (right-angle military flashlight body)
            CreatePart("Body", PrimitiveType.Cylinder, _flashlightRoot,
                Vector3.zero, Quaternion.identity, new Vector3(0.028f, 0.048f, 0.028f), _bodyMat);

            // Forward-facing optical bezel head
            CreatePart("BezelHead", PrimitiveType.Cylinder, _flashlightRoot,
                new Vector3(0f, 0.032f, 0.018f), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.036f, 0.022f, 0.036f), _bezelMat);

            // Recessed emissive lens disc
            var lens = CreatePart("Lens", PrimitiveType.Cylinder, _flashlightRoot,
                new Vector3(0f, 0.032f, 0.040f), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.030f, 0.004f, 0.030f), _lensMat);
            // Align a forward child transform so lensTransform.forward points out of the bezel (+Z in flashlight local)
            var fwdAnchor = new GameObject("LensForward");
            fwdAnchor.transform.SetParent(_flashlightRoot, false);
            fwdAnchor.transform.localPosition = new Vector3(0f, 0.032f, 0.042f);
            fwdAnchor.transform.localRotation = Quaternion.identity;
            _lensTransform = fwdAnchor.transform;
            if (lens != null) lens.shadowCastingMode = ShadowCastingMode.Off;

            // Back mounting clip plate flush against the sweater/strap
            CreatePart("StrapClip", PrimitiveType.Cube, _flashlightRoot,
                new Vector3(0f, 0.002f, -0.016f), Quaternion.identity, new Vector3(0.034f, 0.064f, 0.012f), _bodyMat);
        }

        private void BuildLights()
        {
            _cookieTex = CreateTacticalCookieTexture();

            var pivotGo = new GameObject("Flashlight_AimPivot");
            _aimPivot = pivotGo.transform;
            _aimPivot.position = _lensTransform.position + _lensTransform.forward * lensForwardClearance;
            _aimPivot.rotation = Quaternion.LookRotation(_playerTransform.forward, Vector3.up);

            // Primary shadow-casting volumetric beam (TLOU tactical hotspot + ring)
            var mainGo = new GameObject("Flashlight_MainSpot");
            mainGo.transform.SetParent(_aimPivot, false);
            _mainSpot = mainGo.AddComponent<Light>();
            _mainSpot.type = LightType.Spot;
            _mainSpot.lightUnit = LightUnit.Lumen;
            _mainSpot.intensity = mainIntensityLumens;
            _mainSpot.range = mainRange;
            _mainSpot.spotAngle = mainSpotAngle;
            _mainSpot.innerSpotAngle = mainInnerSpotAngle;
            _mainSpot.useColorTemperature = true;
            _mainSpot.colorTemperature = mainColorTemp;
            _mainSpot.color = Color.white;
            _mainSpot.shadows = LightShadows.Soft;
            _mainSpot.cookie = _cookieTex;

            var hdMain = mainGo.AddComponent<HDAdditionalLightData>();
            hdMain.EnableShadows(true);
            hdMain.SetShadowResolution(1024);
            hdMain.slopeBias = 0.55f;
            hdMain.normalBias = 0.65f;
            hdMain.affectsVolumetric = true;
            hdMain.volumetricDimmer = volumetricDimmer;
            hdMain.useContactShadow.useOverride = true;
            hdMain.useContactShadow.@override = true;

            // Soft wide peripheral spill (shadowless, zero volumetric overdraw)
            var spillGo = new GameObject("Flashlight_SpillSpot");
            spillGo.transform.SetParent(_aimPivot, false);
            _spillSpot = spillGo.AddComponent<Light>();
            _spillSpot.type = LightType.Spot;
            _spillSpot.lightUnit = LightUnit.Lumen;
            _spillSpot.intensity = spillIntensityLumens;
            _spillSpot.range = spillRange;
            _spillSpot.spotAngle = spillSpotAngle;
            _spillSpot.innerSpotAngle = 35f;
            _spillSpot.useColorTemperature = true;
            _spillSpot.colorTemperature = 5200f;
            _spillSpot.color = Color.white;
            _spillSpot.shadows = LightShadows.None;

            var hdSpill = spillGo.AddComponent<HDAdditionalLightData>();
            hdSpill.EnableShadows(false);
            hdSpill.affectsVolumetric = false;
        }

        private static MeshRenderer CreatePart(string name, PrimitiveType type, Transform parent,
            Vector3 localPos, Quaternion localRot, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            var col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            var mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
            }
            return mr;
        }

        private static void SetUnlitColor(Material m, Color c)
        {
            if (m.HasProperty("_UnlitColor")) m.SetColor("_UnlitColor", c);
            else m.color = c;
        }

        private static Texture2D CreateTacticalCookieTexture()
        {
            const int sz = 256;
            var tex = new Texture2D(sz, sz, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y / (float)(sz - 1)) * 2f - 1f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x / (float)(sz - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    // Bright broad tactical hotspot + lifted wide mid-beam fill + soft outer feather
                    float hotspot = Mathf.Exp(-r * r * 4.8f) * 0.95f;
                    float midRing = Mathf.Exp(-Mathf.Pow((r - 0.60f) / 0.18f, 2f)) * 0.28f;
                    float baseFill = SmoothRange(0.98f, 0.25f, r) * 0.68f;
                    float outerMask = SmoothRange(1.0f, 0.80f, r);
                    float v = Mathf.Clamp01((hotspot + midRing + baseFill) * outerMask);
                    pixels[y * sz + x] = new Color(v, v, v, v);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(true);
            return tex;
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private void CreateAudio()
        {
            _audioSource = gameObject.AddComponent<AudioSource>();
            _audioSource.spatialBlend = 0f;
            _audioSource.playOnAwake = false;
            _audioSource.volume = clickVolume;

            _clickOnClip = CreateClickClip("Flashlight_ClickOn", 1.0f, 1850f, 401);
            _clickOffClip = CreateClickClip("Flashlight_ClickOff", 0.72f, 1320f, 402);
        }

        private static AudioClip CreateClickClip(string name, float crispness, float baseFreq, int seed)
        {
            const int sr = 22050;
            int len = (int)(sr * 0.085f);
            float[] data = new float[len];
            var rng = new System.Random(seed);
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)sr;
                float n = (float)(rng.NextDouble() * 2.0 - 1.0);
                // Crisp dual mechanical snap
                float snap1 = Mathf.Exp(-t * 140f) * (Mathf.Sin(t * baseFreq * Mathf.PI * 2f) * 0.55f + n * 0.65f);
                float snap2 = t > 0.018f
                    ? Mathf.Exp(-(t - 0.018f) * 190f) * (Mathf.Sin((t - 0.018f) * baseFreq * 1.25f * Mathf.PI * 2f) * 0.45f + n * 0.45f)
                    : 0f;
                data[i] = Mathf.Clamp((snap1 + snap2 * 0.75f) * crispness * 0.9f, -1f, 1f);
            }
            var clip = AudioClip.Create(name, len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        private void OnGUI()
        {
            if (_gfxUi != null && _gfxUi.IsOpen) return;
            EnsureHudStyles();

            const float w = 158f;
            const float h = 28f;
            Rect r = new Rect(18f, Screen.height - 46f, w, h);
            GUI.Box(r, GUIContent.none, _hudLabelStyle);

            Color old = GUI.color;
            GUI.color = _isOn ? new Color(1.0f, 0.85f, 0.42f, 0.98f) : new Color(0.55f, 0.60f, 0.64f, 0.65f);
            GUI.DrawTexture(new Rect(r.x + 10f, r.y + 9f, 10f, 10f), _hudDotTex);
            GUI.color = old;

            GUI.Label(new Rect(r.x + 26f, r.y, w - 32f, h),
                _isOn ? "[F / R3] Fener: AÇIK" : "[F / R3] Fener: KAPALI",
                new GUIStyle(GUI.skin.label)
                {
                    fontSize = 11,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleLeft,
                    normal = { textColor = _isOn ? new Color(0.98f, 0.95f, 0.86f) : new Color(0.76f, 0.80f, 0.84f) }
                });
        }

        private void EnsureHudStyles()
        {
            if (_hudLabelStyle != null) return;
            _hudBgTex = new Texture2D(1, 1);
            _hudBgTex.SetPixel(0, 0, new Color(0.05f, 0.07f, 0.09f, 0.72f));
            _hudBgTex.Apply();
            _hudLabelStyle = new GUIStyle(GUI.skin.box) { normal = { background = _hudBgTex } };

            const int ds = 32;
            _hudDotTex = new Texture2D(ds, ds, TextureFormat.RGBA32, false);
            _hudDotTex.wrapMode = TextureWrapMode.Clamp;
            var dp = new Color[ds * ds];
            for (int y = 0; y < ds; y++)
            {
                float ny = (y / (float)(ds - 1)) * 2f - 1f;
                for (int x = 0; x < ds; x++)
                {
                    float nx = (x / (float)(ds - 1)) * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    dp[y * ds + x] = new Color(1f, 1f, 1f, SmoothRange(0.92f, 0.65f, d));
                }
            }
            _hudDotTex.SetPixels(dp);
            _hudDotTex.Apply();
        }
    }
}
