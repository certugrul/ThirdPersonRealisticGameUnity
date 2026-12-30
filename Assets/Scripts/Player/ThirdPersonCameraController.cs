using Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LostTemple.Player
{
    /// <summary>
    /// The Last of Us–inspired over-the-shoulder third-person camera built on Cinemachine 2.
    /// Exposes live-tunable offset, distance, height, shoulder framing, damping, FOV,
    /// wall collision deocclusion, and automatic narrow-corridor pullback.
    /// </summary>
    [DisallowMultipleComponent]
    public class ThirdPersonCameraController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Transform cameraPivot;
        [SerializeField] private CinemachineVirtualCamera virtualCamera;
        [SerializeField] private ThirdPersonPlayerController playerController;

        [Header("Framing (Over-the-Shoulder)")]
        [Tooltip("Base offset relative to the camera pivot (fine-tuning on top of Height and Shoulder Offset).")]
        [SerializeField] private Vector3 followOffset = new Vector3(0f, 0f, 0f);
        [Tooltip("Default distance behind the player.")]
        [SerializeField] [Range(0.8f, 6f)] private float cameraDistance = 2.35f;
        [Tooltip("Pivot height (human eye level when standing).")]
        [SerializeField] [Range(0.8f, 2.2f)] private float cameraHeight = 1.58f;
        [Tooltip("Crouched pivot height.")]
        [SerializeField] [Range(0.6f, 1.5f)] private float crouchCameraHeight = 1.08f;
        [Tooltip("Horizontal shoulder offset so the character stays off-center.")]
        [SerializeField] [Range(0f, 1.2f)] private float shoulderOffset = 0.48f;
        [Tooltip("Vertical look-up/down clamp in degrees.")]
        [SerializeField] private float minPitch = -35f;
        [SerializeField] private float maxPitch = 65f;

        [Header("Look & Smoothing")]
        [SerializeField] [Range(0.02f, 1.5f)] private float rotationSpeed = 0.16f;
        [SerializeField] private Vector3 cameraDamping = new Vector3(0.06f, 0.10f, 0.03f);
        [SerializeField] [Range(0.01f, 0.35f)] private float lookSmoothTime = 0.045f;
        [SerializeField] [Range(35f, 85f)] private float fieldOfView = 52f;
        [SerializeField] [Range(35f, 95f)] private float sprintFieldOfView = 54.5f;
        [SerializeField] private float fovLerpSpeed = 6f;
        [SerializeField] private float brakeInertiaOffset = -0.09f;
        [SerializeField] private float brakeInertiaLerpSpeed = 4.5f;

        [Header("Tight Space & Collision")]
        [SerializeField] private LayerMask collisionLayers = ~0;
        [SerializeField] [Range(0.1f, 0.6f)] private float cameraRadius = 0.24f;
        [SerializeField] [Range(0.6f, 2f)] private float minTightSpaceDistance = 1.1f;
        [SerializeField] [Range(0.5f, 3f)] private float lateralProbeDistance = 1.35f;
        [SerializeField] private float distanceAdjustSpeed = 8f;

        [Header("Shoulder Swap & Cursor")]
        [SerializeField] private bool startRightShoulder = true;
        [SerializeField] private bool lockCursorOnStart = true;
        [SerializeField] private bool invertY = false;

        [Header("Handheld Camera Weight (TLOU Feel)")]
        [SerializeField] private float idleBreathDrift = 0.007f;
        [SerializeField] private float walkBobAmount = 0.014f;
        [SerializeField] private float sprintBobAmount = 0.024f;
        [SerializeField] private float strideLateralSway = 0.010f;
        [SerializeField] private float maxTurnDutchRoll = 0.65f;
        [SerializeField] private float maxLandingDip = -0.13f;

        [Header("Gamepad / DualSense Look")]
        [SerializeField] [Range(40f, 360f)] private float gamepadYawSpeed = 165f;
        [SerializeField] [Range(30f, 260f)] private float gamepadPitchSpeed = 120f;
        [SerializeField] [Range(0.05f, 0.35f)] private float gamepadLookDeadzone = 0.12f;
        [SerializeField] [Range(1.0f, 3.0f)] private float gamepadLookCurveExponent = 1.8f;

        private Cinemachine3rdPersonFollow _thirdPersonFollow;
        private float _targetYaw;
        private float _targetPitch = 8f;
        private float _currentYaw;
        private float _currentPitch = 8f;
        private float _yawVelocity;
        private float _pitchVelocity;

        private float _currentHeight;
        private float _currentDistance;
        private float _currentShoulderSide; // 1 = right, 0 = left
        private float _targetShoulderSide;
        private float _currentFov;
        private float _currentBrakeInertia;
        private float _bobPhase;
        private float _currentRoll;
        private float _landingDip;
        private float _landingDipVel;

        public float CameraLandingDip => _landingDip;
        public bool IsRightShoulder => _targetShoulderSide > 0.5f;

        public Transform CameraPivot => cameraPivot;
        public CinemachineVirtualCamera VirtualCamera => virtualCamera;
        public float Yaw => _currentYaw;
        public float Pitch => _currentPitch;

        public Vector3 FollowOffset
        {
            get => followOffset;
            set => followOffset = value;
        }

        public float CameraDistance
        {
            get => cameraDistance;
            set => cameraDistance = Mathf.Clamp(value, 0.8f, 6f);
        }

        public float CameraHeight
        {
            get => cameraHeight;
            set => cameraHeight = Mathf.Clamp(value, 0.8f, 2.2f);
        }

        public float ShoulderOffset
        {
            get => shoulderOffset;
            set => shoulderOffset = Mathf.Clamp(value, 0f, 1.2f);
        }

        public float RotationSpeed
        {
            get => rotationSpeed;
            set => rotationSpeed = Mathf.Clamp(value, 0.02f, 1.5f);
        }

        public Vector3 CameraDamping
        {
            get => cameraDamping;
            set => cameraDamping = value;
        }

        public float FieldOfView
        {
            get => fieldOfView;
            set => fieldOfView = Mathf.Clamp(value, 35f, 85f);
        }

        public void SetupReferences(Transform pivot, CinemachineVirtualCamera vcam, ThirdPersonPlayerController controller)
        {
            cameraPivot = pivot;
            virtualCamera = vcam;
            playerController = controller;
            CacheThirdPersonFollow();
            ApplyImmediateSettings();
        }

        private void Awake()
        {
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();

            CacheThirdPersonFollow();

            // Exclude Player layer from camera collision
            int playerLayer = gameObject.layer;
            if (playerLayer >= 0 && collisionLayers == ~0)
                collisionLayers = ~(1 << playerLayer);

            _targetShoulderSide = startRightShoulder ? 1f : 0f;
            _currentShoulderSide = _targetShoulderSide;
            _currentHeight = cameraHeight;
            _currentDistance = cameraDistance;
            _currentFov = fieldOfView;

            float initialYaw = cameraPivot != null ? cameraPivot.eulerAngles.y : transform.eulerAngles.y;
            _targetYaw = initialYaw;
            _currentYaw = initialYaw;
            _targetPitch = 8f;
            _currentPitch = 8f;

            ApplyImmediateSettings();
        }

        private void Start()
        {
            if (lockCursorOnStart)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void OnEnable()
        {
            if (playerController != null)
                playerController.OnLanded += HandleLanded;
        }

        private void OnDisable()
        {
            if (playerController != null)
                playerController.OnLanded -= HandleLanded;
        }

        private void HandleLanded(float impactSpeed)
        {
            float weight = Mathf.Clamp01(Mathf.InverseLerp(3.0f, 13f, impactSpeed));
            if (weight > 0.05f)
                _landingDipVel += Mathf.Lerp(-0.55f, -1.65f, weight);
        }

        private void OnValidate()
        {
            CacheThirdPersonFollow();
            if (_thirdPersonFollow != null && !Application.isPlaying)
            {
                _thirdPersonFollow.Damping = cameraDamping;
                _thirdPersonFollow.CameraDistance = cameraDistance;
                _thirdPersonFollow.ShoulderOffset = new Vector3(
                    shoulderOffset + followOffset.x,
                    followOffset.y,
                    followOffset.z);
                _thirdPersonFollow.CameraRadius = cameraRadius;
                _thirdPersonFollow.CameraCollisionFilter = collisionLayers;
            }
            if (virtualCamera != null && !Application.isPlaying)
            {
                virtualCamera.m_Lens.FieldOfView = fieldOfView;
            }
        }

        private void LateUpdate()
        {
            if (cameraPivot == null) return;

            HandleCursorToggle();
            HandleShoulderSwap();
            ReadLookInput();
            UpdatePivotRotation();
            UpdatePivotHeight();
            UpdateFollowParameters();
        }

        private void CacheThirdPersonFollow()
        {
            if (virtualCamera == null) return;
            _thirdPersonFollow = virtualCamera.GetCinemachineComponent<Cinemachine3rdPersonFollow>();
            if (_thirdPersonFollow == null)
            {
                _thirdPersonFollow = virtualCamera.AddCinemachineComponent<Cinemachine3rdPersonFollow>();
            }
        }

        private void ApplyImmediateSettings()
        {
            if (cameraPivot != null)
            {
                cameraPivot.localPosition = new Vector3(0f, cameraHeight, 0f);
                cameraPivot.rotation = Quaternion.Euler(_currentPitch, _currentYaw, 0f);
            }

            if (_thirdPersonFollow != null)
            {
                _thirdPersonFollow.Damping = cameraDamping;
                _thirdPersonFollow.CameraDistance = cameraDistance;
                _thirdPersonFollow.ShoulderOffset = new Vector3(
                    shoulderOffset + followOffset.x,
                    followOffset.y,
                    followOffset.z);
                _thirdPersonFollow.CameraSide = startRightShoulder ? 1f : 0f;
                _thirdPersonFollow.CameraRadius = cameraRadius;
                _thirdPersonFollow.CameraCollisionFilter = collisionLayers;
                _thirdPersonFollow.VerticalArmLength = 0.08f;
            }

            if (virtualCamera != null)
            {
                virtualCamera.m_Lens.FieldOfView = fieldOfView;
            }
        }

        private void HandleCursorToggle()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }

            var mouse = Mouse.current;
            if (mouse != null && mouse.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked && lockCursorOnStart)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }

        private void HandleShoulderSwap()
        {
            var kb = Keyboard.current;
            var gp = Gamepad.current;
            if ((kb != null && kb.qKey.wasPressedThisFrame)
                || (gp != null && gp.rightShoulder.wasPressedThisFrame))
            {
                _targetShoulderSide = _targetShoulderSide > 0.5f ? 0f : 1f;
            }
            _currentShoulderSide = Mathf.Lerp(_currentShoulderSide, _targetShoulderSide, Time.deltaTime * 6f);
        }

        private void ReadLookInput()
        {
            var mouse = Mouse.current;
            if (mouse != null)
            {
                // Allow orbiting when cursor is locked or right mouse button is held
                bool canLook = Cursor.lockState == CursorLockMode.Locked || mouse.rightButton.isPressed;
                if (canLook)
                {
                    Vector2 delta = mouse.delta.ReadValue();
                    float yawDelta = delta.x * rotationSpeed;
                    float pitchDelta = delta.y * rotationSpeed * (invertY ? 1f : -1f);

                    _targetYaw += yawDelta;
                    _targetPitch = Mathf.Clamp(_targetPitch + pitchDelta, minPitch, maxPitch);
                }
            }

            // DualSense / Gamepad right stick look (works regardless of cursor lock state)
            var gp = Gamepad.current;
            if (gp != null)
            {
                Vector2 raw = gp.rightStick.ReadValue();
                float mag = raw.magnitude;
                if (mag > gamepadLookDeadzone)
                {
                    float normMag = Mathf.Clamp01((mag - gamepadLookDeadzone) / Mathf.Max(1f - gamepadLookDeadzone, 0.001f));
                    float curved = Mathf.Pow(normMag, gamepadLookCurveExponent);
                    Vector2 stick = (raw / mag) * curved;

                    _targetYaw += stick.x * gamepadYawSpeed * Time.deltaTime;
                    _targetPitch = Mathf.Clamp(
                        _targetPitch + stick.y * gamepadPitchSpeed * Time.deltaTime * (invertY ? 1f : -1f),
                        minPitch, maxPitch);
                }
            }
        }

        /// <summary>
        /// Programmatic look injection (used for automated camera tests or cutscenes).
        /// </summary>
        public void SetLookAngles(float yaw, float pitch, bool instant = false)
        {
            _targetYaw = yaw;
            _targetPitch = Mathf.Clamp(pitch, minPitch, maxPitch);
            if (instant)
            {
                _currentYaw = _targetYaw;
                _currentPitch = _targetPitch;
                _yawVelocity = 0f;
                _pitchVelocity = 0f;
                if (cameraPivot != null)
                    cameraPivot.rotation = Quaternion.Euler(_currentPitch, _currentYaw, 0f);
            }
        }

        private void UpdatePivotRotation()
        {
            _currentYaw = Mathf.SmoothDampAngle(_currentYaw, _targetYaw, ref _yawVelocity, lookSmoothTime);
            _currentPitch = Mathf.SmoothDamp(_currentPitch, _targetPitch, ref _pitchVelocity, lookSmoothTime);

            // Ultra-subtle Dutch roll leaning into high-speed turns (TLOU handheld feel)
            float speedFactor = playerController != null ? Mathf.Clamp01(playerController.CurrentSpeed / 5.5f) : 0f;
            float yawRate = playerController != null ? playerController.YawRate : 0f;
            float targetRoll = Mathf.Clamp(-yawRate * 0.005f, -maxTurnDutchRoll, maxTurnDutchRoll) * speedFactor;
            _currentRoll = Mathf.Lerp(_currentRoll, targetRoll, Time.deltaTime * 6f);

            cameraPivot.rotation = Quaternion.Euler(_currentPitch, _currentYaw, _currentRoll);
        }

        private void UpdatePivotHeight()
        {
            float dt = Time.deltaTime;
            bool crouching = playerController != null && playerController.IsCrouching;
            bool grounded = playerController == null || playerController.IsGrounded;
            float speed = playerController != null ? playerController.CurrentSpeed : 0f;

            float baseHeight = crouching ? crouchCameraHeight : cameraHeight;
            _currentHeight = Mathf.Lerp(_currentHeight, baseHeight, dt * 4.5f);

            // Step damped vertical landing-dip spring
            const float omega = 18f;
            const float zeta = 0.68f;
            float acc = -omega * omega * _landingDip - 2f * zeta * omega * _landingDipVel;
            _landingDipVel += acc * dt;
            _landingDip = Mathf.Clamp(_landingDip + _landingDipVel * dt, maxLandingDip, 0.03f);

            // Organic handheld breathing drift when idle + subtle stride cadence when moving
            float t = Time.time;
            float driftX = (Mathf.PerlinNoise(t * 0.35f, 1.3f) - 0.5f) * 2f * idleBreathDrift;
            float driftY = (Mathf.PerlinNoise(2.7f, t * 0.30f) - 0.5f) * 2f * idleBreathDrift;

            float bobY = 0f;
            float swayX = 0f;
            if (grounded && speed > 0.35f)
            {
                float cadenceFreq = speed > 4.2f ? 11.2f : 7.4f;
                _bobPhase += dt * cadenceFreq;
                float bobAmp = speed > 4.2f ? sprintBobAmount : walkBobAmount * Mathf.Clamp01(speed / 1.6f);
                bobY = Mathf.Sin(_bobPhase * 2f) * bobAmp;
                swayX = Mathf.Cos(_bobPhase) * strideLateralSway * Mathf.Clamp01(speed / 4.5f);
            }

            cameraPivot.localPosition = new Vector3(driftX + swayX, _currentHeight + driftY + bobY + _landingDip, 0f);
        }

        private void UpdateFollowParameters()
        {
            if (_thirdPersonFollow == null) return;

            float desiredDistance = ComputeTightSpaceDistance();
            _currentDistance = Mathf.Lerp(_currentDistance, desiredDistance, Time.deltaTime * distanceAdjustSpeed);

            float targetBrakeInertia = (playerController != null && playerController.IsBraking) ? brakeInertiaOffset : 0f;
            _currentBrakeInertia = Mathf.Lerp(_currentBrakeInertia, targetBrakeInertia, Time.deltaTime * brakeInertiaLerpSpeed);

            _thirdPersonFollow.CameraDistance = _currentDistance + _currentBrakeInertia;
            _thirdPersonFollow.Damping = cameraDamping;
            _thirdPersonFollow.ShoulderOffset = new Vector3(
                shoulderOffset + followOffset.x,
                followOffset.y,
                followOffset.z);
            _thirdPersonFollow.CameraSide = _currentShoulderSide;
            _thirdPersonFollow.CameraRadius = cameraRadius;
            _thirdPersonFollow.CameraCollisionFilter = collisionLayers;

            if (virtualCamera != null)
            {
                // Only widen FOV subtly while sprinting on the ground so jumps never rubber-band the camera zoom
                bool sprinting = playerController != null
                                 && playerController.IsGrounded
                                 && playerController.IsSprinting
                                 && playerController.CurrentSpeed > 4.8f;
                float targetFov = sprinting ? sprintFieldOfView : fieldOfView;
                _currentFov = Mathf.Lerp(_currentFov, targetFov, Time.deltaTime * fovLerpSpeed);
                virtualCamera.m_Lens.FieldOfView = _currentFov;
            }
        }

        /// <summary>
        /// Probes left and right corridors around the pivot so the camera pulls closer
        /// smoothly in narrow passages instead of oscillating against walls.
        /// </summary>
        private float ComputeTightSpaceDistance()
        {
            Vector3 origin = cameraPivot.position;
            Vector3 right = cameraPivot.right;

            float leftSpace = lateralProbeDistance;
            float rightSpace = lateralProbeDistance;

            if (Physics.SphereCast(origin, 0.16f, -right, out RaycastHit hitLeft, lateralProbeDistance, collisionLayers, QueryTriggerInteraction.Ignore))
                leftSpace = hitLeft.distance;

            if (Physics.SphereCast(origin, 0.16f, right, out RaycastHit hitRight, lateralProbeDistance, collisionLayers, QueryTriggerInteraction.Ignore))
                rightSpace = hitRight.distance;

            float combinedWidth = leftSpace + rightSpace;
            float tightness = Mathf.Clamp01(Mathf.InverseLerp(lateralProbeDistance * 2f, 1.3f, combinedWidth));
            float tightDistance = Mathf.Lerp(cameraDistance, minTightSpaceDistance, tightness);

            // Direct rear pullback check (complements Cinemachine3rdPersonFollow built-in collision)
            Vector3 shoulderWorld = origin + right * (Mathf.Lerp(-shoulderOffset, shoulderOffset, _currentShoulderSide));
            Vector3 backDir = -cameraPivot.forward;
            if (Physics.SphereCast(shoulderWorld, cameraRadius, backDir, out RaycastHit hitBack, tightDistance, collisionLayers, QueryTriggerInteraction.Ignore))
            {
                return Mathf.Clamp(hitBack.distance - 0.08f, 0.55f, tightDistance);
            }

            return tightDistance;
        }
    }
}
