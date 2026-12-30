using System.Collections;
using System.Collections.Generic;
using LostTemple.Environment;
using LostTemple.Graphics;
using LostTemple.Player;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LostTemple.Character
{
    /// <summary>
    /// Interactive ground pickup & hinged right-hand carry controller for the Vintage Storm Lantern.
    /// - Walks smoothly over to the EXACT Frame-50 right-hand reach offset (no teleporting/sliding!).
    /// - Crossfades seamlessly on EllieAnimator Base Layer ("LanternPickup" -> "IdleState") while ramping
    ///   right-arm LanternHoldLayer weight in parallel (no PlayableGraph cut!).
    /// - Keeps Lantern_Handle fixed in Ellie's hand at Lantern_GripPoint while reparenting the lantern
    ///   body under Lantern_BodySwingPivot at the eyelet hinge so the lantern swings realistically with
    ///   linear acceleration inertia, turn-whip centrifugal yaw, run stride, and weather wind.
    /// </summary>
    [DefaultExecutionOrder(180)]
    public class VintageLanternPickup : MonoBehaviour
    {
        [Header("Animation Timing")]
        [SerializeField] private AnimationClip pickupClip;
        [SerializeField] private AnimationClip putDownClip;
        [SerializeField] private string pickupStateName = "LanternPickup";
        [SerializeField] private string putDownStateName = "LanternPutDown";
        [SerializeField] private string idleStateName = "IdleState";
        [SerializeField] private float grabFrame = 50f;
        [SerializeField] private float releaseFrame = 39f;
        [SerializeField] private float clipFps = 30f;
        [SerializeField] private float pickupAnimSpeed = 1.45f;
        [SerializeField] private float putDownAnimSpeed = 1.45f;
        [SerializeField] [Range(0.55f, 0.95f)] private float pickupBlendOutNormalized = 0.74f;
        [SerializeField] [Range(0.0f, 0.25f)] private float putDownStartNormalized = 0.12f;

        [Header("Interaction & Exact Reach Offset")]
        [SerializeField] private float awarenessRadius = 11.0f;
        [SerializeField] private float interactRadius = 2.4f;
        [SerializeField] private float walkApproachSpeed = 1.45f;
        // Measured Frame-50 right-hand grip offset in Player local space (x = right, y = forward)
        [SerializeField] private Vector2 grabHandOffsetXZ = new Vector2(0.267f, 0.351f);
        [SerializeField] private string promptLabel = "Feneri Al";
        [SerializeField] private string keyText = "E / △";

        [Header("Carry Layer (EllieAnimator)")]
        [SerializeField] private string lanternLayerName = "LanternHoldLayer";
        [SerializeField] private float holdWeightIdleWalk = 0.95f;
        [SerializeField] private float holdWeightSprint = 0.78f;
        [SerializeField] private float holdBlendSpeed = 4.5f;
        [SerializeField] private Vector3 heldLanternLocalEuler = new Vector3(270f, 180f, 0f);

        [Header("Fixed Handle & Forward/Back Hinged Body")]
        [SerializeField] private Vector3 gripLocalOffsetInHand = new Vector3(0.008f, -0.008f, -0.020f);
        [SerializeField] private bool enablePalmDownGrip = true;
        [SerializeField] private float forearmPronateShare = 0.38f;
        [SerializeField] private float palmDownExtraRollDeg = 0f;
        [SerializeField] private float fingerPocketPalmOffset = 0.008f;
        [SerializeField] private float pendulumStiffness = 14.0f;
        [SerializeField] private float pendulumDamping = 2.0f;
        [SerializeField] private float inertiaGain = 5.2f;
        [SerializeField] private float runTrailGain = 2.4f;
        [SerializeField] private float strideSwingStrength = 0.85f;
        [SerializeField] private float windStrengthStorm = 0.65f;
        [SerializeField] private float windStrengthSunny = 0.15f;
        [SerializeField] private float maxPitchForwardDeg = 30f;
        [SerializeField] private float maxPitchBackwardDeg = 38f;
        [SerializeField] private float maxSwingVelDeg = 220f;

        [Header("Flame Flicker")]
        [SerializeField] private float baseLumens = 520f;
        [SerializeField] private float flickerAmount = 0.14f;
        [SerializeField] private float flickerSpeed = 4.2f;

        public bool IsPickingUp { get; private set; }
        public bool IsPuttingDown { get; private set; }
        public bool IsHeld { get; private set; }

        private WorldInteractMarker _marker;
        private Collider _lanternCollider;
        private Light _flameLight;
        private Transform _gripPoint;
        private Transform _handleTransform;
        private Transform _bodySwingPivot;
        private Transform _player;
        private Animator _animator;
        private DualSenseController _dualSense;

        private Transform _rightLowerArm;
        private Transform _rightHand;
        private Transform _rightIndexProx;
        private Transform _rightMiddleProx;
        private Transform _rightMiddleInter;
        private Transform _rightMiddleDist;
        private Transform _rightLittleProx;
        private float _palmDownWeight;
        private float _lastPalmDownDot;

        private Transform _handPivot;
        private Vector3 _prevPivotPos;
        private Vector3 _smoothedPivotVel;
        private Vector3 _prevSmoothedVel;
        private Vector3 _smoothedAccel;
        private float _stridePhase;
        private float _windSeed;

        private float _bodyPitchDeg;    // pure X-axis swing: -fwd .. +back (Lantern_Handle stays 100% fixed!)
        private float _bodyPitchVel;
        private Vector3 _hingeLocalInLantern;
        private bool _handleStraightened;
        private float _appliedHandleTiltDeg;
        private Quaternion _handleFixedLocalRotInPivot = Quaternion.identity;
        private Vector3 _origHandleLocalPos;
        private Quaternion _origHandleLocalRot = Quaternion.identity;
        private Vector3 _origGripLocalPos;
        private Quaternion _origGripLocalRot = Quaternion.identity;
        private readonly Dictionary<Transform, (Vector3 pos, Quaternion rot)> _origChildLocalTransforms =
            new Dictionary<Transform, (Vector3 pos, Quaternion rot)>();
        private float _groundBottomOffsetLocalY;
        private float _flickerSeed;

        private int _lanternLayerIndex = -1;
        private float _currentHoldWeight;
        private float _grabHandErrorAtGrab = -1f;

        // Micro-settle after Frame 50 grab (prevents any 1-frame snap)
        private bool _isSettlingGrip;
        private float _settleT;
        private Vector3 _settleStartLocalPos;
        private Vector3 _settleTargetLocalPos;

        private void Awake()
        {
            _flickerSeed = Random.Range(1f, 91f);
            _windSeed = Random.Range(3f, 73f);

            _lanternCollider = GetComponent<Collider>();
            _flameLight = GetComponentInChildren<Light>(true);
            if (_flameLight != null)
                baseLumens = _flameLight.intensity;

            _gripPoint = FindChildRecursive(transform, "Lantern_GripPoint");
            _handleTransform = FindChildRecursive(transform, "Lantern_Handle");

            if (_handleTransform != null)
            {
                _origHandleLocalPos = _handleTransform.localPosition;
                _origHandleLocalRot = _handleTransform.localRotation;
            }
            if (_gripPoint != null)
            {
                _origGripLocalPos = _gripPoint.localPosition;
                _origGripLocalRot = _gripPoint.localRotation;
            }

            _origChildLocalTransforms.Clear();
            foreach (Transform ch in transform)
                _origChildLocalTransforms[ch] = (ch.localPosition, ch.localRotation);

            float minRendY = float.MaxValue;
            foreach (var r in GetComponentsInChildren<Renderer>(true))
            {
                if (r.bounds.min.y < minRendY)
                    minRendY = r.bounds.min.y;
            }
            _groundBottomOffsetLocalY = minRendY < float.MaxValue
                ? Mathf.Max(0f, transform.position.y - minRendY)
                : 0f;

            _marker = GetComponent<WorldInteractMarker>();
            if (_marker == null)
                _marker = gameObject.AddComponent<WorldInteractMarker>();

            _marker.UseCustomAnchor = true;
            _marker.WorldAnchor = transform.position + Vector3.up * 0.38f;
            _marker.AwarenessRadius = awarenessRadius;
            _marker.InteractRadius = interactRadius;
            _marker.PromptLabel = promptLabel;
            _marker.KeyText = keyText;
            _marker.IsHidden = false;
        }

        private void Start()
        {
            ResolvePlayer();
        }

        private void ResolvePlayer()
        {
            if (_player != null) return;
            var pGo = GameObject.Find("Player");
            if (pGo != null)
            {
                _player = pGo.transform;
                var model = _player.Find("Model");
                _animator = model != null ? model.GetComponent<Animator>() : pGo.GetComponentInChildren<Animator>();
                _dualSense = pGo.GetComponent<DualSenseController>();
                if (_animator != null)
                {
                    _lanternLayerIndex = _animator.GetLayerIndex(lanternLayerName);
                    if (_animator.isHuman)
                    {
                        _rightLowerArm = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                        _rightHand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
                        _rightIndexProx = _animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
                        _rightMiddleProx = _animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
                        _rightMiddleInter = _animator.GetBoneTransform(HumanBodyBones.RightMiddleIntermediate);
                        _rightMiddleDist = _animator.GetBoneTransform(HumanBodyBones.RightMiddleDistal);
                        _rightLittleProx = _animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);
                    }
                }
            }
        }

        private void Update()
        {
            UpdateFlameFlicker();
            UpdateHoldLayerWeight();

            if (IsPickingUp || IsPuttingDown) return;

            ResolvePlayer();
            if (_player == null) return;

            if (IsHeld)
            {
                bool grounded = _animator == null || (_animator.GetBool("IsGrounded") && !_animator.GetBool("IsTraversing"));
                if (!grounded) return;

                bool gPressed = Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame;
                bool ePressed = (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
                             || (Gamepad.current != null && Gamepad.current.buttonNorth.wasPressedThisFrame);

                if (gPressed || (ePressed && !IsOtherInteractableInRange()))
                    StartCoroutine(PutDownRoutine());
                return;
            }

            if (_marker != null)
                _marker.WorldAnchor = transform.position + Vector3.up * 0.38f;

            Vector3 a = _player.position;
            Vector3 b = transform.position;
            a.y = 0f; b.y = 0f;
            if (Vector3.Distance(a, b) > interactRadius) return;

            bool pressed = false;
            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
                pressed = true;
            if (!pressed && Gamepad.current != null && Gamepad.current.buttonNorth.wasPressedThisFrame)
                pressed = true;

            if (pressed)
                StartCoroutine(PickupRoutine());
        }

        private bool IsOtherInteractableInRange()
        {
            if (_player == null) return false;
            Vector3 p = _player.position; p.y = 0f;
            var markers = FindObjectsByType<WorldInteractMarker>(FindObjectsInactive.Exclude);
            for (int i = 0; i < markers.Length; i++)
            {
                var m = markers[i];
                if (m == null || m == _marker || m.IsHidden) continue;
                Vector3 mp = m.UseCustomAnchor ? m.WorldAnchor : m.transform.position;
                mp.y = 0f;
                if (Vector3.Distance(p, mp) <= m.InteractRadius + 0.6f)
                    return true;
            }
            return false;
        }

        public void TriggerPickupForTest()
        {
            if (IsHeld || IsPickingUp || IsPuttingDown) return;
            ResolvePlayer();
            if (_player == null) return;
            StartCoroutine(PickupRoutine());
        }

        public void TriggerPutDownForTest()
        {
            if (!IsHeld || IsPickingUp || IsPuttingDown) return;
            ResolvePlayer();
            if (_player == null) return;
            StartCoroutine(PutDownRoutine());
        }

        public void AddSwingImpulseForTest(float pitchVelDegPerSec)
        {
            _bodyPitchVel += pitchVelDegPerSec;
        }

        public string GetStateSummary()
        {
            string parentName = transform.parent != null ? transform.parent.name : "ROOT";
            float lw = (_animator != null && _lanternLayerIndex >= 0) ? _animator.GetLayerWeight(_lanternLayerIndex) : -1f;
            float spd = _animator != null ? _animator.GetFloat("Speed") : -1f;
            bool hasPivot = _bodySwingPivot != null;
            float eyeletSep = -1f;
            if (_bodySwingPivot != null)
            {
                Vector3 expectedHinge = transform.TransformPoint(_hingeLocalInLantern);
                eyeletSep = Vector3.Distance(_bodySwingPivot.position, expectedHinge);
            }
            float handleFixedErrDeg = (_handleTransform != null && _handPivot != null)
                ? Quaternion.Angle(_handleTransform.rotation, _handPivot.rotation * _handleFixedLocalRotInPivot)
                : -1f;
            float gripAboveHingeXZ = -1f;
            if (_gripPoint != null)
            {
                Vector3 expectedHinge = _bodySwingPivot != null
                    ? _bodySwingPivot.position
                    : GetHingeWorld();
                Vector3 delta = _gripPoint.position - expectedHinge;
                gripAboveHingeXZ = new Vector2(delta.x, delta.z).magnitude;
            }
            return $"isPickingUp={IsPickingUp} isPuttingDown={IsPuttingDown} isHeld={IsHeld} parent={parentName} hasBodyPivot={hasPivot} bodyPitchDeg={_bodyPitchDeg:F1} tiltFixDeg={_appliedHandleTiltDeg:F1} gripXZ={gripAboveHingeXZ:F4}m palmDownDot={_lastPalmDownDot:F3} handleFixedErrDeg={handleFixedErrDeg:F2} eyeletSep={eyeletSep:F4}m grabHandErr={_grabHandErrorAtGrab:F3}m holdW={lw:F2} animSpd={spd:F2}";
        }

        private IEnumerator PickupRoutine()
        {
            IsPickingUp = true;
            if (_marker != null) _marker.IsHidden = true;

            var tpc = _player.GetComponent<ThirdPersonPlayerController>();
            var traversal = _player.GetComponent<PlayerTraversalController>();
            var ikCtrl = _player.GetComponent<PlayerIKController>();
            var cc = _player.GetComponent<CharacterController>();

            bool prevTpc = tpc != null && tpc.enabled;
            bool prevTrav = traversal != null && traversal.enabled;
            bool prevIk = ikCtrl != null && ikCtrl.enabled;

            if (tpc != null) tpc.enabled = false;
            if (traversal != null) traversal.enabled = false;
            if (ikCtrl != null) ikCtrl.enabled = false;

            // 1. Natural slide-free turn-and-walk approach to the exact Frame-50 right-hand reach offset
            Vector3 lanternGripPos = _gripPoint != null ? _gripPoint.position : transform.position;
            Vector3 toLantern = lanternGripPos - _player.position;
            toLantern.y = 0f;
            float dist = toLantern.magnitude;
            Vector3 approachDir = dist > 0.001f ? toLantern / dist : _player.forward;
            Vector3 approachRight = Vector3.Cross(Vector3.up, approachDir).normalized;

            Vector3 targetXZ = new Vector3(lanternGripPos.x, 0f, lanternGripPos.z)
                               - approachDir * grabHandOffsetXZ.y
                               - approachRight * grabHandOffsetXZ.x;

            if (cc != null) cc.enabled = true;
            float curSpeed = _animator != null ? Mathf.Max(0f, _animator.GetFloat("Speed")) : 0f;
            float walkTimeout = 3.2f;
            float walkElapsed = 0f;

            Vector3 rem = targetXZ - new Vector3(_player.position.x, 0f, _player.position.z);
            if (rem.magnitude > 0.08f)
            {
                while (walkElapsed < walkTimeout)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.0001f, 0.05f);
                    walkElapsed += dt;

                    rem = targetXZ - new Vector3(_player.position.x, 0f, _player.position.z);
                    float remDist = rem.magnitude;
                    if (remDist <= 0.08f) break;

                    Vector3 moveDir = rem / remDist;
                    float angleDeg = Vector3.SignedAngle(_player.forward, moveDir, Vector3.up);
                    Quaternion goalRot = Quaternion.LookRotation(moveDir, Vector3.up);
                    _player.rotation = Quaternion.RotateTowards(_player.rotation, goalRot, 340f * dt);

                    // Turn first before accelerating forward (eliminates sideways foot sliding!)
                    float cosA = Mathf.Clamp01(Mathf.Cos(angleDeg * Mathf.Deg2Rad));
                    float align = cosA * cosA;
                    float desiredSpeed = Mathf.Lerp(0.35f, walkApproachSpeed, Mathf.Clamp01(remDist / 0.45f)) * align;
                    float accelRate = desiredSpeed > curSpeed ? 3.2f : 5.5f;
                    curSpeed = Mathf.MoveTowards(curSpeed, desiredSpeed, accelRate * dt);

                    // Move strictly along _player.forward so feet match Walk forward stride
                    if (cc != null)
                        cc.Move((_player.forward * curSpeed + Vector3.down * 6f) * dt);
                    else
                        _player.position += _player.forward * (curSpeed * dt);

                    Vector3 localDir = _player.InverseTransformDirection(moveDir);
                    SetWalkAnimParams(curSpeed, localDir, angleDeg);
                    yield return null;
                }
            }

            // Smooth arrival deceleration (~0.14s) while turning cleanly to face approachDir
            Quaternion startRot = _player.rotation;
            Quaternion targetRot = Quaternion.LookRotation(approachDir, Vector3.up);
            float decelDur = 0.14f;
            float decelT = 0f;
            while (decelT < decelDur)
            {
                float dt = Mathf.Clamp(Time.deltaTime, 0.0001f, 0.05f);
                decelT += dt;
                float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(decelT / decelDur));
                _player.rotation = Quaternion.Slerp(startRot, targetRot, u);
                curSpeed = Mathf.MoveTowards(curSpeed, 0f, 6.5f * dt);
                if (curSpeed > 0.02f && cc != null)
                    cc.Move((_player.forward * curSpeed + Vector3.down * 6f) * dt);
                float remAngle = Vector3.SignedAngle(_player.forward, approachDir, Vector3.up);
                SetWalkAnimParams(curSpeed, Vector3.forward, remAngle);
                yield return null;
            }
            _player.rotation = targetRot;
            SetWalkAnimParams(0f, Vector3.zero, 0f);

            float speed = Mathf.Max(0.25f, pickupAnimSpeed);
            float rawClipLen = pickupClip != null ? pickupClip.length : 3.967f;
            float fullClipLen = rawClipLen / speed;
            float grabTime = Mathf.Clamp((grabFrame / Mathf.Max(1f, clipFps)) / speed, 0.1f, fullClipLen - 0.50f);
            float blendOutNorm = Mathf.Clamp(pickupBlendOutNormalized, 0.58f, 0.92f);
            float blendOutStart = Mathf.Max(grabTime + 0.25f, (rawClipLen * blendOutNorm) / speed);
            float holdRampStart = Mathf.Max(grabTime + 0.10f, (rawClipLen * Mathf.Max(0.50f, blendOutNorm - 0.09f)) / speed);
            float blendOutDur = 0.24f;
            float clipLen = Mathf.Min(fullClipLen, blendOutStart + blendOutDur);

            // 2. Seamless Base Layer crossfade into "LanternPickup" (NO PlayableGraph cut!)
            bool crossfadedBack = false;
            if (_animator != null && _animator.HasState(0, Animator.StringToHash(pickupStateName)))
            {
                _animator.CrossFadeInFixedTime(pickupStateName, 0.16f, 0);
            }

            float elapsed = 0f;
            bool attached = false;
            while (elapsed < clipLen)
            {
                float dt = Time.deltaTime;
                elapsed += dt;

                if (!attached && elapsed >= grabTime)
                {
                    AttachToRightHand();
                    attached = true;
                    if (_dualSense != null)
                        _dualSense.TriggerRumblePulse(0.25f, 0.35f, 0.14f);
                }

                // 3. Ramp LanternHoldLayer to full holdWeightIdleWalk BEFORE crossfading Base Layer to IdleState
                //    (prevents Base Layer Idle from pulling the hand down before LanternHoldLayer takes over)
                if (attached && elapsed >= holdRampStart && _lanternLayerIndex >= 0 && !crossfadedBack)
                {
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(holdRampStart, blendOutStart, elapsed));
                    _currentHoldWeight = Mathf.Lerp(0f, holdWeightIdleWalk, u);
                    _animator.SetLayerWeight(_lanternLayerIndex, _currentHoldWeight);
                }

                if (attached && elapsed >= blendOutStart && !crossfadedBack)
                {
                    if (_lanternLayerIndex >= 0)
                    {
                        _currentHoldWeight = holdWeightIdleWalk;
                        _animator.SetLayerWeight(_lanternLayerIndex, _currentHoldWeight);
                    }
                    if (_animator != null && _animator.HasState(0, Animator.StringToHash(idleStateName)))
                    {
                        _animator.CrossFadeInFixedTime(idleStateName, blendOutDur, 0);
                        crossfadedBack = true;
                    }
                }
                yield return null;
            }

            if (!attached)
                AttachToRightHand();

            if (!crossfadedBack && _animator != null && _animator.HasState(0, Animator.StringToHash(idleStateName)))
                _animator.CrossFadeInFixedTime(idleStateName, 0.12f, 0);

            if (tpc != null) tpc.enabled = prevTpc;
            if (traversal != null) traversal.enabled = prevTrav;
            if (ikCtrl != null) ikCtrl.enabled = prevIk;

            IsPickingUp = false;
            IsHeld = true;
        }

        private void AttachToRightHand()
        {
            if (_lanternCollider != null)
                _lanternCollider.enabled = false;

            if (_animator == null || !_animator.isHuman) return;

            Transform rightHand = _rightHand != null ? _rightHand : _animator.GetBoneTransform(HumanBodyBones.RightHand);
            if (rightHand == null) return;

            Vector3 handGripWorld = ComputePalmDownGripWorld(out _);
            _palmDownWeight = 0f;

            if (_gripPoint != null)
                _grabHandErrorAtGrab = Vector3.Distance(handGripWorld, _gripPoint.position);

            Vector3 fwd = _player != null ? _player.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();

            // Hand pivot fixed inside Ellie's finger curl (keeps Lantern_Handle rock-solid in her hand!)
            var pivotGo = new GameObject("Lantern_HandPivot");
            _handPivot = pivotGo.transform;
            _handPivot.SetParent(rightHand, false);
            _handPivot.position = handGripWorld;
            _handPivot.localPosition += gripLocalOffsetInHand;
            _handPivot.rotation = Quaternion.LookRotation(fwd, Vector3.up);

            // Orient the lantern upright with its eyelet hinge axis aligned straight across Ellie's hand
            // (stripping the arbitrary ground placement yaw so the body swings cleanly forward/back).
            Quaternion targetLanternWorldRot = _handPivot.rotation * Quaternion.Euler(heldLanternLocalEuler);
            Vector3 preAttachPos = transform.position;

            // Straighten Lantern_Handle (and Lantern_GripPoint) around the exact eyelet hinge axis
            // so the wire bail stands 100% dead-vertical above the lantern's center of gravity when held.
            transform.rotation = targetLanternWorldRot;
            StraightenHandleAroundHinge();

            // Compute exact target position so Lantern_GripPoint lands on _handPivot origin
            Vector3 targetOffsetWorld = _gripPoint != null ? (_handPivot.position - _gripPoint.position) : Vector3.zero;
            Vector3 targetWorldPos = transform.position + targetOffsetWorld;

            transform.SetParent(_handPivot, true);
            if (_handleTransform != null)
                _handleFixedLocalRotInPivot = Quaternion.Inverse(_handPivot.rotation) * _handleTransform.rotation;
            _settleTargetLocalPos = _handPivot.InverseTransformPoint(targetWorldPos);

            // Smooth 0.10s micro-settle for any 1-2cm residual terrain slope offset instead of 1-frame snap
            Vector3 startLocalPos = _handPivot.InverseTransformPoint(preAttachPos);
            if ((_settleTargetLocalPos - startLocalPos).sqrMagnitude > 0.00001f)
            {
                _settleStartLocalPos = startLocalPos;
                _settleT = 0f;
                _isSettlingGrip = true;
                transform.localPosition = startLocalPos;
            }
            else
            {
                transform.localPosition = _settleTargetLocalPos;
                _isSettlingGrip = false;
            }

            // Build hinged Lantern_BodySwingPivot at the eyelet center so ONLY the lantern body swings
            // while Lantern_Handle stays fixed inside Ellie's hand!
            SetupBodySwingPivot();

            _prevPivotPos = _handPivot.position;
            _smoothedPivotVel = Vector3.zero;
            _prevSmoothedVel = Vector3.zero;
            _smoothedAccel = Vector3.zero;
            _bodyPitchDeg = 0f;
            _bodyPitchVel = 0f;
        }

        private Vector3 GetHingeWorld()
        {
            var eL = FindChildRecursive(transform, "Lantern_HandleEyelet_L")?.GetComponent<Renderer>();
            var eR = FindChildRecursive(transform, "Lantern_HandleEyelet_R")?.GetComponent<Renderer>();
            return (eL != null && eR != null)
                ? 0.5f * (eL.bounds.center + eR.bounds.center)
                : transform.TransformPoint(new Vector3(0f, 0f, 0.239f));
        }

        private Vector3 GetEyeletAxis()
        {
            var eL = FindChildRecursive(transform, "Lantern_HandleEyelet_L")?.GetComponent<Renderer>();
            var eR = FindChildRecursive(transform, "Lantern_HandleEyelet_R")?.GetComponent<Renderer>();
            if (eL != null && eR != null)
            {
                Vector3 axis = eR.bounds.center - eL.bounds.center;
                if (axis.sqrMagnitude > 0.00001f)
                    return axis.normalized;
            }
            return _handPivot != null ? _handPivot.right : transform.right;
        }

        private void StraightenHandleAroundHinge()
        {
            if (_handleStraightened || _handPivot == null || _gripPoint == null || _handleTransform == null)
                return;

            Vector3 hingeWorld = GetHingeWorld();
            Vector3 hingeAxis = GetEyeletAxis();
            Vector3 hingeToGrip = _gripPoint.position - hingeWorld;
            Vector3 hingeToGripPerp = Vector3.ProjectOnPlane(hingeToGrip, hingeAxis);
            if (hingeToGripPerp.sqrMagnitude < 0.00001f)
                return;

            float tiltDeg = Vector3.SignedAngle(hingeToGripPerp, Vector3.up, hingeAxis);
            if (Mathf.Abs(tiltDeg) > 0.05f)
            {
                _handleTransform.RotateAround(hingeWorld, hingeAxis, tiltDeg);
                if (!_gripPoint.IsChildOf(_handleTransform))
                    _gripPoint.RotateAround(hingeWorld, hingeAxis, tiltDeg);
                _appliedHandleTiltDeg = tiltDeg;
            }
            _handleStraightened = true;
        }

        private void SetupBodySwingPivot()
        {
            if (_bodySwingPivot != null) return;

            Vector3 hingeWorld = GetHingeWorld();

            // Cache exact hinge coordinate in transform local space (0.00mm separation!)
            _hingeLocalInLantern = transform.InverseTransformPoint(hingeWorld);

            var swingGo = new GameObject("Lantern_BodySwingPivot");
            _bodySwingPivot = swingGo.transform;
            _bodySwingPivot.position = hingeWorld;
            _bodySwingPivot.rotation = _handPivot.rotation;
            _bodySwingPivot.SetParent(transform, true);

            // Reparent every child EXCEPT the fixed wire handle and grip marker under Lantern_BodySwingPivot
            var toMove = new List<Transform>();
            foreach (Transform ch in transform)
            {
                if (ch == _bodySwingPivot) continue;
                if (ch == _handleTransform || ch == _gripPoint) continue;
                if (ch.name == "Lantern_Handle" || ch.name == "Lantern_GripPoint") continue;
                toMove.Add(ch);
            }
            for (int i = 0; i < toMove.Count; i++)
                toMove[i].SetParent(_bodySwingPivot, true);
        }

        private Vector3 ComputePalmDownGripWorld(out Vector3 palmDir)
        {
            palmDir = Vector3.down;
            if (_rightHand == null)
                return transform.position;

            if (_rightMiddleProx != null && _rightIndexProx != null && _rightLittleProx != null)
            {
                Vector3 handFwd = (_rightMiddleProx.position - _rightHand.position).normalized;
                Vector3 idxToLit = (_rightLittleProx.position - _rightIndexProx.position).normalized;
                Vector3 c = Vector3.Cross(handFwd, idxToLit);
                if (c.sqrMagnitude > 0.0001f)
                    palmDir = -c.normalized;
            }

            if (_rightMiddleProx != null && _rightMiddleInter != null && _rightMiddleDist != null)
            {
                return _rightMiddleProx.position * 0.22f
                     + _rightMiddleInter.position * 0.52f
                     + _rightMiddleDist.position * 0.26f
                     + palmDir * fingerPocketPalmOffset;
            }

            if (_rightMiddleProx != null)
                return Vector3.Lerp(_rightHand.position, _rightMiddleProx.position, 0.85f);

            return _rightHand.position + _rightHand.forward * 0.06f;
        }

        private void ApplyPalmDownGripPose(float weight)
        {
            if (!enablePalmDownGrip || weight <= 0.001f || _rightLowerArm == null || _rightHand == null
                || _rightIndexProx == null || _rightMiddleProx == null || _rightLittleProx == null)
                return;

            Vector3 forearmAxis = (_rightHand.position - _rightLowerArm.position);
            forearmAxis = forearmAxis.sqrMagnitude > 0.0001f ? forearmAxis.normalized : _rightHand.up;

            Vector3 handFwd = (_rightMiddleProx.position - _rightHand.position).normalized;
            Vector3 idxToLit = (_rightLittleProx.position - _rightIndexProx.position).normalized;
            Vector3 palmDir = -Vector3.Cross(handFwd, idxToLit).normalized;

            Vector3 curPalmPerp = Vector3.ProjectOnPlane(palmDir, forearmAxis);
            Vector3 tgtPalmPerp = Vector3.ProjectOnPlane(Vector3.down, forearmAxis);
            if (curPalmPerp.sqrMagnitude > 0.0001f && tgtPalmPerp.sqrMagnitude > 0.0001f)
            {
                float pronateDeg = (Vector3.SignedAngle(curPalmPerp, tgtPalmPerp, forearmAxis) + palmDownExtraRollDeg) * Mathf.Clamp01(weight);
                float forearmShare = Mathf.Clamp01(forearmPronateShare);
                _rightLowerArm.Rotate(forearmAxis, pronateDeg * forearmShare, Space.World);
                _rightHand.Rotate(forearmAxis, pronateDeg * (1f - forearmShare), Space.World);
            }
        }

        private IEnumerator PutDownRoutine()
        {
            IsPuttingDown = true;
            IsHeld = false;

            var tpc = _player.GetComponent<ThirdPersonPlayerController>();
            var traversal = _player.GetComponent<PlayerTraversalController>();
            var ikCtrl = _player.GetComponent<PlayerIKController>();
            var cc = _player.GetComponent<CharacterController>();

            bool prevTpc = tpc != null && tpc.enabled;
            bool prevTrav = traversal != null && traversal.enabled;
            bool prevIk = ikCtrl != null && ikCtrl.enabled;

            if (tpc != null) tpc.enabled = false;
            if (traversal != null) traversal.enabled = false;
            if (ikCtrl != null) ikCtrl.enabled = false;

            // Smooth stop before bending down (skip decel wait when already stationary)
            float curSpeed = _animator != null ? Mathf.Max(0f, _animator.GetFloat("Speed")) : 0f;
            if (curSpeed > 0.05f)
            {
                float decelDur = 0.14f;
                float decelT = 0f;
                while (decelT < decelDur)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.0001f, 0.05f);
                    decelT += dt;
                    curSpeed = Mathf.MoveTowards(curSpeed, 0f, 6.5f * dt);
                    if (curSpeed > 0.02f && cc != null)
                        cc.Move((_player.forward * curSpeed + Vector3.down * 6f) * dt);
                    SetWalkAnimParams(curSpeed, Vector3.forward, 0f);
                    yield return null;
                }
            }
            SetWalkAnimParams(0f, Vector3.zero, 0f);

            float speed = Mathf.Max(0.25f, putDownAnimSpeed);
            float rawClipLen = putDownClip != null ? putDownClip.length : 2.833f;
            float startNorm = Mathf.Clamp(putDownStartNormalized, 0f, 0.25f);
            float clipLen = (rawClipLen * (1f - startNorm)) / speed;
            float releaseNorm = Mathf.Clamp01((releaseFrame / Mathf.Max(1f, clipFps)) / rawClipLen);
            float releaseTime = Mathf.Clamp(((releaseNorm - startNorm) * rawClipLen) / speed, 0.08f, clipLen - 0.30f);
            float blendOutStart = clipLen - 0.30f;

            // Crossfade directly into the descending portion of LanternPutDown (skips the initial upward lift)
            bool crossfadedBack = false;
            int putDownHash = Animator.StringToHash(putDownStateName);
            if (_animator != null && _animator.HasState(0, putDownHash))
                _animator.CrossFade(putDownHash, 0.08f, 0, startNorm);

            float startHoldW = _currentHoldWeight;
            float elapsed = 0f;
            bool released = false;
            while (elapsed < clipLen)
            {
                float dt = Time.deltaTime;
                elapsed += dt;

                // Keep LanternHoldLayer locked briefly while Base Layer enters PutDown, then fade smoothly over 0.04s .. 0.16s
                if (_lanternLayerIndex >= 0 && _currentHoldWeight > 0.0001f && elapsed >= 0.04f)
                {
                    float u = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.04f, 0.16f, elapsed));
                    _currentHoldWeight = Mathf.Lerp(startHoldW, 0f, u);
                    _animator.SetLayerWeight(_lanternLayerIndex, _currentHoldWeight);
                }

                if (!released && elapsed >= releaseTime)
                {
                    DetachToGround();
                    released = true;
                    if (_dualSense != null)
                        _dualSense.TriggerRumblePulse(0.15f, 0.25f, 0.10f);
                }

                if (released && elapsed >= blendOutStart && !crossfadedBack)
                {
                    if (_animator != null && _animator.HasState(0, Animator.StringToHash(idleStateName)))
                    {
                        _animator.CrossFadeInFixedTime(idleStateName, 0.35f, 0);
                        crossfadedBack = true;
                    }
                }
                yield return null;
            }

            if (!released)
                DetachToGround();

            if (_lanternLayerIndex >= 0)
            {
                _currentHoldWeight = 0f;
                _animator.SetLayerWeight(_lanternLayerIndex, 0f);
            }

            if (!crossfadedBack && _animator != null && _animator.HasState(0, Animator.StringToHash(idleStateName)))
                _animator.CrossFadeInFixedTime(idleStateName, 0.12f, 0);

            if (tpc != null) tpc.enabled = prevTpc;
            if (traversal != null) traversal.enabled = prevTrav;
            if (ikCtrl != null) ikCtrl.enabled = prevIk;

            IsPuttingDown = false;
        }

        private void DetachToGround()
        {
            Vector3 fwd = _player != null ? _player.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 dropPos = transform.position;
            transform.SetParent(null, true);

            if (_bodySwingPivot != null)
            {
                // Reset swing pivot to upright BEFORE reparenting so mid-swing pitch is never baked into children!
                _bodySwingPivot.rotation = _handPivot != null
                    ? _handPivot.rotation
                    : transform.rotation * Quaternion.Inverse(Quaternion.Euler(heldLanternLocalEuler));

                var toRestore = new List<Transform>();
                foreach (Transform ch in _bodySwingPivot)
                    toRestore.Add(ch);
                for (int i = 0; i < toRestore.Count; i++)
                {
                    var ch = toRestore[i];
                    ch.SetParent(transform, true);
                    if (_origChildLocalTransforms.TryGetValue(ch, out var orig))
                    {
                        ch.localPosition = orig.pos;
                        ch.localRotation = orig.rot;
                    }
                }
                Destroy(_bodySwingPivot.gameObject);
                _bodySwingPivot = null;
            }

            if (_handPivot != null)
            {
                Destroy(_handPivot.gameObject);
                _handPivot = null;
            }

            // Restore exact original ground handle & grip transforms (zero drift across Pickup <-> PutDown cycles!)
            if (_handleTransform != null)
            {
                _handleTransform.localPosition = _origHandleLocalPos;
                _handleTransform.localRotation = _origHandleLocalRot;
            }
            if (_gripPoint != null)
            {
                _gripPoint.localPosition = _origGripLocalPos;
                _gripPoint.localRotation = _origGripLocalRot;
            }

            _handleStraightened = false;
            _appliedHandleTiltDeg = 0f;
            _bodyPitchDeg = 0f;
            _bodyPitchVel = 0f;
            _isSettlingGrip = false;
            _palmDownWeight = 0f;

            // Snap cleanly onto ground surface ignoring Player hierarchy
            float groundY = dropPos.y;
            bool foundGround = false;
            var hits = Physics.RaycastAll(dropPos + Vector3.up * 0.9f, Vector3.down, 3.0f, ~0, QueryTriggerInteraction.Ignore);
            float bestDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                var t = hits[i].transform;
                if (t == transform || t.IsChildOf(transform)) continue;
                if (_player != null && (t == _player || t.IsChildOf(_player))) continue;
                if (hits[i].distance < bestDist)
                {
                    bestDist = hits[i].distance;
                    groundY = hits[i].point.y;
                    foundGround = true;
                }
            }
            if (!foundGround && Terrain.activeTerrain != null)
                groundY = Terrain.activeTerrain.SampleHeight(dropPos) + Terrain.activeTerrain.transform.position.y;

            transform.position = new Vector3(dropPos.x, groundY + _groundBottomOffsetLocalY, dropPos.z);
            transform.rotation = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(heldLanternLocalEuler);

            if (_lanternCollider != null)
                _lanternCollider.enabled = true;
            if (_marker != null)
            {
                _marker.WorldAnchor = transform.position + Vector3.up * 0.38f;
                _marker.IsHidden = false;
            }
        }

        private void LateUpdate()
        {
            if ((!IsHeld && !IsPickingUp && !IsPuttingDown) || _handPivot == null) return;

            float dt = Mathf.Clamp(Time.deltaTime, 0.0001f, 0.033f);

            // Keep palm-down pronation continuous across Carry Idle and PutDown descent (prevents Humanoid wrist flip!)
            float targetPalmW = 0f;
            if (IsPuttingDown && _handPivot != null)
                targetPalmW = 1f;
            else if (IsHeld || IsPickingUp)
                targetPalmW = Mathf.Clamp01(_currentHoldWeight / Mathf.Max(0.01f, holdWeightIdleWalk));
            float palmRate = IsPuttingDown ? 6.0f : 3.2f;
            _palmDownWeight = Mathf.MoveTowards(_palmDownWeight, targetPalmW, dt * palmRate);
            ApplyPalmDownGripPose(_palmDownWeight);

            // Lock Lantern_Handle 100% upright & seated inside Ellie's pronated curled finger pocket
            Vector3 fwd = _player != null ? _player.forward : Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.0001f) fwd = Vector3.forward;
            fwd.Normalize();
            Quaternion upright = Quaternion.LookRotation(fwd, Vector3.up);
            _handPivot.rotation = upright;

            Vector3 livePalmDir;
            Vector3 liveGripWorld = ComputePalmDownGripWorld(out livePalmDir);
            _lastPalmDownDot = Vector3.Dot(livePalmDir, Vector3.down);
            _handPivot.position = liveGripWorld + _handPivot.TransformVector(gripLocalOffsetInHand);

            // Finish smooth grip micro-settle if active
            if (_isSettlingGrip)
            {
                _settleT += dt / 0.10f;
                if (_settleT >= 1f)
                {
                    transform.localPosition = _settleTargetLocalPos;
                    _isSettlingGrip = false;
                }
                else
                {
                    float u = Mathf.SmoothStep(0f, 1f, _settleT);
                    transform.localPosition = Vector3.Lerp(_settleStartLocalPos, _settleTargetLocalPos, u);
                }
            }

            if (_bodySwingPivot == null) return;

            // Low-pass filtered kinematics (prevents sprint jitter while keeping real run/stop momentum)
            Vector3 pivotPos = _handPivot.position;
            Vector3 rawVel = (pivotPos - _prevPivotPos) / dt;
            if ((pivotPos - _prevPivotPos).sqrMagnitude > 2.25f)
            {
                _prevPivotPos = pivotPos;
                _smoothedPivotVel = Vector3.zero;
                _prevSmoothedVel = Vector3.zero;
                _smoothedAccel = Vector3.zero;
                _bodyPitchDeg = 0f;
                _bodyPitchVel = 0f;
                _bodySwingPivot.rotation = upright;
                return;
            }
            _prevPivotPos = pivotPos;

            StepBodyPitch(rawVel, fwd, dt, Time.time);
        }

        /// <summary>
        /// Steps the pure single-axis X-pitch pendulum from hand world velocity.
        /// Public so Play Mode verification can feed exact sprint/stop velocity profiles.
        /// </summary>
        public void StepBodyPitch(Vector3 rawVel, Vector3 fwd, float dt, float tNow)
        {
            if (_bodySwingPivot == null || _handPivot == null) return;
            dt = Mathf.Clamp(dt, 0.0001f, 0.033f);

            _smoothedPivotVel = Vector3.Lerp(_smoothedPivotVel, rawVel, 1f - Mathf.Exp(-14f * dt));
            Vector3 rawAccel = Vector3.ClampMagnitude((_smoothedPivotVel - _prevSmoothedVel) / dt, 26f);
            _prevSmoothedVel = _smoothedPivotVel;
            _smoothedAccel = Vector3.Lerp(_smoothedAccel, rawAccel, 1f - Mathf.Exp(-14f * dt));

            float fwdSpeed = Mathf.Clamp(Vector3.Dot(_smoothedPivotVel, fwd), -3.5f, 7.0f);
            float fwdAccel = Vector3.Dot(_smoothedAccel, fwd);

            // Forward/back rhythmic stride bob scaled by walking/running speed
            float absSpeed = Mathf.Abs(fwdSpeed);
            _stridePhase += absSpeed * 2.2f * dt;
            float strideDrive = Mathf.Sin(_stridePhase) * Mathf.Clamp01(absSpeed / 3.5f) * strideSwingStrength;

            // Gentle forward/back breeze only (calm when idle)
            bool isStorm = true;
            var gm = GraphicsManager.Instance;
            if (gm != null)
                isStorm = gm.CurrentSettings.weatherMode == 0;
            float windAmp = isStorm ? windStrengthStorm : windStrengthSunny;
            float gustZ = (Mathf.PerlinNoise(tNow * 0.75f, _windSeed + 3.2f) - 0.5f) * 2f * windAmp;

            // Positive pitch (+X) tilts the hanging lantern bottom backward (-fwd); negative tilts forward (+fwd).
            float targetTrailDeg = Mathf.Clamp(fwdSpeed * runTrailGain, -10f, 22f);
            float drive = fwdAccel * inertiaGain * 28f + strideDrive * 24f + gustZ * 12f;
            float spring = -( _bodyPitchDeg - targetTrailDeg ) * pendulumStiffness - _bodyPitchVel * pendulumDamping;

            _bodyPitchVel = Mathf.Clamp(_bodyPitchVel + (drive + spring) * dt, -maxSwingVelDeg, maxSwingVelDeg);
            _bodyPitchDeg = Mathf.Clamp(_bodyPitchDeg + _bodyPitchVel * dt, -maxPitchForwardDeg, maxPitchBackwardDeg);

            _bodySwingPivot.rotation = _handPivot.rotation * Quaternion.Euler(_bodyPitchDeg, 0f, 0f);
        }

        private void SetWalkAnimParams(float speed, Vector3 localDir, float turnAngleDeg)
        {
            if (_animator == null) return;
            bool moving = speed > 0.08f;
            float moveScale = Mathf.Clamp01(speed / 0.5f);
            _animator.SetFloat("Speed", speed);
            _animator.SetFloat("GaitSpeed", moving ? Mathf.Clamp01(speed / 1.5f) : 0f);
            _animator.SetFloat("MoveX", localDir.x * moveScale);
            _animator.SetFloat("MoveY", localDir.z * moveScale);
            _animator.SetFloat("TurnAngle", Mathf.Clamp(turnAngleDeg, -90f, 90f));
            _animator.SetBool("IsMoving", moving);
            _animator.SetBool("HasInput", moving);
            _animator.SetBool("IsGrounded", true);
            _animator.SetBool("IsSprinting", false);
            _animator.SetBool("IsCrouching", false);
        }

        private void UpdateHoldLayerWeight()
        {
            if (_animator == null || _lanternLayerIndex < 0 || IsPickingUp || IsPuttingDown) return;

            float target = 0f;
            if (IsHeld)
            {
                bool grounded = _animator.GetBool("IsGrounded");
                bool traversing = _animator.GetBool("IsTraversing");
                bool sprinting = _animator.GetBool("IsSprinting");
                if (grounded && !traversing)
                    target = sprinting ? holdWeightSprint : holdWeightIdleWalk;
            }

            _currentHoldWeight = Mathf.MoveTowards(_currentHoldWeight, target, Time.deltaTime * holdBlendSpeed);
            _animator.SetLayerWeight(_lanternLayerIndex, _currentHoldWeight);
        }

        private void UpdateFlameFlicker()
        {
            if (_flameLight == null) return;
            float n1 = Mathf.PerlinNoise(Time.time * flickerSpeed, _flickerSeed);
            float n2 = Mathf.PerlinNoise(Time.time * flickerSpeed * 2.3f, _flickerSeed + 7.1f);
            float f = 1f + ((n1 * 0.65f + n2 * 0.35f) * 2f - 1f) * flickerAmount;
            _flameLight.intensity = baseLumens * f;
        }

        private static Transform FindChildRecursive(Transform parent, string targetName)
        {
            foreach (Transform ch in parent)
            {
                if (ch.name == targetName) return ch;
                var found = FindChildRecursive(ch, targetName);
                if (found != null) return found;
            }
            return null;
        }
    }
}
