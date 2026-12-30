using UnityEngine;
using UnityEngine.InputSystem;

namespace LostTemple.Player
{
    /// <summary>
    /// Grounded, human-feeling third-person CharacterController built for the New Input System
    /// and synchronized to a single Humanoid Animator Blend Tree (no foot sliding).
    /// Controls: WASD (move), Mouse (camera), Left Shift (run/sprint), Left Ctrl (crouch), Space (jump).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [DisallowMultipleComponent]
    public class ThirdPersonPlayerController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonCameraController cameraController;

        [Header("Movement Speeds (Matched to Mixamo Stride Lengths)")]
        [SerializeField] private float walkSpeed = 1.6f;
        [SerializeField] private float runSpeed = 4.5f;
        [SerializeField] private float sprintSpeed = 6.6f;
        [SerializeField] private float crouchWalkSpeed = 1.2f;
        [SerializeField] private float strafeSpeedMultiplier = 0.92f;

        [Header("Acceleration & Feel (TLOU Nonlinear Braking)")]
        [SerializeField] private float acceleration = 7.2f;
        [SerializeField] private float walkDeceleration = 11f;
        [SerializeField] private float plantDeceleration = 11f;
        [SerializeField] private float catchDeceleration = 7.5f;
        [SerializeField] private float plantPhaseDuration = 0.22f;
        [SerializeField] private float pivotDeceleration = 18f;
        [SerializeField] private float walkTurnSmoothTime = 0.12f;
        [SerializeField] private float sprintTurnSmoothTime = 0.22f;
        [SerializeField] private bool strafeFacingCamera = false;
        [SerializeField] private float hardStopSpeedThreshold = 3.5f;
        [SerializeField] private float walkStopSpeedThreshold = 1.15f;
        [Tooltip("Toggle off to test pure procedural heel-brake without Mixamo Stop/RunStop animation clips.")]
        [SerializeField] private bool useStopAnimations = false;

        [Header("Jump & Gravity (3-Tier Gait Jumps & Dynamic Momentum)")]
        [SerializeField] private float jumpHeightStand = 0.75f;
        [SerializeField] private float jumpHeightWalk = 0.85f;
        [SerializeField] private float jumpHeightRun = 1.28f;
        [SerializeField] private float gravity = -19.62f;
        [SerializeField] private float fallGravityMultiplier = 1.35f;
        [SerializeField] private float groundedDownforce = -3.5f;
        [SerializeField] private float coyoteTime = 0.12f;
        [SerializeField] private float jumpBufferTime = 0.12f;
        [SerializeField] private float airAcceleration = 1.1f;
        [SerializeField] private float airDeceleration = 0.65f;
        [SerializeField] private float jumpMomentumBoost = 1.10f;
        [SerializeField] private float landingMomentumKeep = 0.85f;
        [SerializeField] private float groundCheckRadius = 0.14f;
        [SerializeField] private float groundCheckOffset = 0.14f;
        [SerializeField] private LayerMask groundLayers = ~0;

        [Header("Dynamic Banking / Lean")]
        [SerializeField] private float maxTurnLean = 8f;
        [SerializeField] private float leanSmoothSpeed = 7f;

        [Header("Crouch Capsule")]
        [SerializeField] private float standingHeight = 1.80f;
        [SerializeField] private float crouchingHeight = 1.15f;
        [SerializeField] private float crouchTransitionSpeed = 4.5f;
        [SerializeField] private bool holdToCrouch = false;

        [Header("Slope & Stairs")]
        [SerializeField] private float stepOffset = 0.42f;
        [SerializeField] private float slopeLimit = 45f;

        [Header("Idle Variations")]
        [SerializeField] private float idleVariationMinInterval = 6f;
        [SerializeField] private float idleVariationMaxInterval = 12f;

        [Header("Gamepad / DualSense")]
        [SerializeField] [Range(0.05f, 0.35f)] private float stickDeadzone = 0.14f;
        [SerializeField] [Range(0.3f, 0.8f)] private float analogMinWalkMultiplier = 0.48f;
        [SerializeField] private bool enableL3SprintToggle = true;

        // Animator parameter hashes
        private static readonly int HashMoveX = Animator.StringToHash("MoveX");
        private static readonly int HashMoveY = Animator.StringToHash("MoveY");
        private static readonly int HashSpeed = Animator.StringToHash("Speed");
        private static readonly int HashGaitSpeed = Animator.StringToHash("GaitSpeed");
        private static readonly int HashTurnAngle = Animator.StringToHash("TurnAngle");
        private static readonly int HashVerticalVelocity = Animator.StringToHash("VerticalVelocity");
        private static readonly int HashJumpSpeed = Animator.StringToHash("JumpSpeed");
        private static readonly int HashJumpVariant = Animator.StringToHash("JumpVariant");
        private static readonly int HashAirTime = Animator.StringToHash("AirTime");
        private static readonly int HashFallHeight = Animator.StringToHash("FallHeight");
        private static readonly int HashIdleVariant = Animator.StringToHash("IdleVariant");
        private static readonly int HashIsGrounded = Animator.StringToHash("IsGrounded");
        private static readonly int HashIsCrouching = Animator.StringToHash("IsCrouching");
        private static readonly int HashIsMoving = Animator.StringToHash("IsMoving");
        private static readonly int HashHasInput = Animator.StringToHash("HasInput");
        private static readonly int HashIsSprinting = Animator.StringToHash("IsSprinting");
        private static readonly int HashJump = Animator.StringToHash("Jump");
        private static readonly int HashHardStop = Animator.StringToHash("HardStop");
        private static readonly int HashWalkStop = Animator.StringToHash("WalkStop");
        private static readonly int HashTurnLeft = Animator.StringToHash("TurnLeft");
        private static readonly int HashTurnRight = Animator.StringToHash("TurnRight");
        private static readonly int HashTurn180 = Animator.StringToHash("Turn180");

        private CharacterController _cc;
        private Vector3 _horizontalVelocity;
        private float _verticalVelocity;
        private float _turnVelocity;
        private bool _isGrounded;
        private bool _isCrouching;
        private bool _wantsCrouch;
        private bool _isSprinting;
        private Vector3 _groundNormal = Vector3.up;

        private float _idleTimer;
        private float _nextIdleVariantTime = 7f;
        private float _targetIdleVariant;
        private float _currentIdleVariant;
        private float _jumpLockTimer;
        private float _timeSinceGrounded;
        private float _jumpBufferCounter;
        private float _airTime;
        private float _peakAirY;
        private float _fallHeight;
        private float _lastJumpSpeed;
        private int _lastJumpVariant = -1;
        private int _lastWalkJumpFoot;
        private float _prevYaw;
        private float _yawRate;
        private float _brakeTimer;
        private float _brakeElapsed;
        private float _postSprintExhale;
        private bool _isBraking;
        private bool _isPivoting;
        private bool _hasMoveInput;
        private bool _hadMoveInputLastFrame;
        private Vector3 _prevLocalVelocity;
        private Vector3 _localVelocity;
        private Vector3 _localAcceleration;
        private bool _wasGrounded = true;
        private bool _isLedgeSliding;
        private PlayerTraversalController _traversal;
        private bool _gamepadSprintToggle;
        private bool _isGamepadMoveInput;

        public event System.Action<float> OnLanded;

        // Optional external input override for automated verification
        private bool _useExternalInput;
        private Vector2 _externalMoveInput;
        private bool _externalSprint;
        private bool _externalCrouch;
        private bool _externalJumpQueued;

        public bool IsGrounded => _isGrounded;
        public bool IsCrouching => _isCrouching;
        public bool IsSprinting => _isSprinting;
        public bool IsBraking => _isBraking;
        public bool IsPivoting => _isPivoting;
        public bool HasMoveInput => _hasMoveInput;
        public float PostSprintExhale => _postSprintExhale;
        public float CurrentSpeed => _horizontalVelocity.magnitude;
        public float FallHeight => _fallHeight;
        public float YawRate => _yawRate;
        public Vector3 LocalVelocity => _localVelocity;
        public Vector3 LocalAcceleration => _localAcceleration;
        public Vector3 GroundNormal => _groundNormal;
        public Animator CharacterAnimator => animator;

        public void SetupReferences(Animator targetAnimator, ThirdPersonCameraController camController)
        {
            animator = targetAnimator;
            cameraController = camController;
        }

        public void SetExternalInput(Vector2 move, bool sprint, bool crouch, bool jump = false)
        {
            _useExternalInput = true;
            _externalMoveInput = Vector2.ClampMagnitude(move, 1f);
            _externalSprint = sprint;
            _externalCrouch = crouch;
            if (jump) _externalJumpQueued = true;
        }

        public void ClearExternalInput()
        {
            _useExternalInput = false;
            _externalMoveInput = Vector2.zero;
            _externalSprint = false;
            _externalCrouch = false;
            _externalJumpQueued = false;
        }

        private void Awake()
        {
            _cc = GetComponent<CharacterController>();
            if (animator == null)
                animator = GetComponentInChildren<Animator>();
            if (cameraController == null)
                cameraController = GetComponent<ThirdPersonCameraController>();
            _traversal = GetComponent<PlayerTraversalController>();

            _prevYaw = transform.eulerAngles.y;

            _cc.stepOffset = stepOffset;
            _cc.slopeLimit = slopeLimit;
            _cc.height = standingHeight;
            _cc.center = new Vector3(0f, standingHeight * 0.5f, 0f);

            int playerLayer = gameObject.layer;
            if (playerLayer >= 0 && groundLayers == ~0)
                groundLayers = ~(1 << playerLayer);
        }

        public void OnTraversalComplete(Vector3 exitVelocity)
        {
            _horizontalVelocity = exitVelocity;
            _verticalVelocity = groundedDownforce;
            _isGrounded = true;
            _wasGrounded = true;
            _airTime = 0f;
            _fallHeight = 0f;
            _timeSinceGrounded = 0f;
            _jumpLockTimer = 0f;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (_traversal != null && _traversal.IsTraversing)
            {
                UpdateKinematicsTelemetry(dt);
                return;
            }

            CheckGround(dt);
            HandleCrouch(dt);
            HandleMovement(dt);
            HandleJumpAndGravity(dt);
            UpdateKinematicsTelemetry(dt);
            UpdateIdleVariations(dt);
            UpdateAnimator(dt);

            if (_jumpLockTimer > 0f) _jumpLockTimer -= dt;
        }

        private void CheckGround(float dt)
        {
            _isLedgeSliding = false;
            if (_jumpLockTimer > 0f)
            {
                _isGrounded = false;
                _groundNormal = Vector3.up;
                _timeSinceGrounded += dt;
                _airTime += dt;
                _peakAirY = Mathf.Max(_peakAirY, transform.position.y);
                _fallHeight = Mathf.Max(0f, _peakAirY - transform.position.y);
                return;
            }

            Vector3 sphereOrigin = transform.position + Vector3.up * (groundCheckRadius + 0.08f);
            bool castHit = Physics.SphereCast(
                sphereOrigin,
                groundCheckRadius,
                Vector3.down,
                out RaycastHit hit,
                groundCheckOffset + 0.14f,
                groundLayers,
                QueryTriggerInteraction.Ignore) && hit.normal.y > 0.65f;

            if (castHit)
            {
                _isGrounded = true;
                _groundNormal = hit.normal;
            }
            else if (_cc.isGrounded)
            {
                // Detect CharacterController rim-perching over a ledge with no real ground under the feet
                bool hasCenterSupport = Physics.SphereCast(
                    transform.position + Vector3.up * 0.25f,
                    0.10f,
                    Vector3.down,
                    out RaycastHit centerHit,
                    0.62f,
                    groundLayers,
                    QueryTriggerInteraction.Ignore) && centerHit.normal.y > 0.65f;

                if (hasCenterSupport)
                {
                    _isGrounded = true;
                    _groundNormal = centerHit.normal;
                }
                else
                {
                    _isGrounded = false;
                    _groundNormal = Vector3.up;

                    // 8-ray downward ring probe finds which side has the solid ledge and slides cleanly away from it
                    Vector3 solidDirSum = Vector3.zero;
                    float ringR = _cc.radius + 0.04f;
                    for (int i = 0; i < 8; i++)
                    {
                        float rad = i * (Mathf.PI * 0.25f);
                        Vector3 dir = new Vector3(Mathf.Cos(rad), 0f, Mathf.Sin(rad));
                        Vector3 rayStart = transform.position + dir * ringR + Vector3.up * 0.35f;
                        if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit ringHit, 0.65f, groundLayers, QueryTriggerInteraction.Ignore)
                            && ringHit.normal.y > 0.65f)
                        {
                            solidDirSum += dir;
                        }
                    }
                    if (solidDirSum.sqrMagnitude > 0.001f)
                    {
                        Vector3 slideDir = -solidDirSum.normalized;
                        _horizontalVelocity = Vector3.MoveTowards(_horizontalVelocity, slideDir * 2.6f, 18f * dt);
                        _isLedgeSliding = true;
                    }
                }
            }
            else
            {
                _isGrounded = false;
                _groundNormal = Vector3.up;
            }

            if (_isGrounded)
            {
                if (!_wasGrounded)
                {
                    float impactSpeed = Mathf.Abs(Mathf.Min(0f, _verticalVelocity));
                    if (animator != null) animator.ResetTrigger(HashJump);
                    // Preserve momentum smoothly on landing with a subtle natural impact dip
                    if (_airTime > 0.18f && _horizontalVelocity.magnitude > walkSpeed)
                        _horizontalVelocity *= landingMomentumKeep;
                    OnLanded?.Invoke(impactSpeed);
                }
                _timeSinceGrounded = 0f;
                _airTime = 0f;
                _peakAirY = transform.position.y;
                _fallHeight = 0f;
            }
            else
            {
                if (_wasGrounded) _peakAirY = transform.position.y;
                _peakAirY = Mathf.Max(_peakAirY, transform.position.y);
                _fallHeight = Mathf.Max(0f, _peakAirY - transform.position.y);
                _timeSinceGrounded += dt;
                _airTime += dt;
            }
            _wasGrounded = _isGrounded;
        }

        private Gamepad GetActiveGamepad() => Gamepad.current;

        private static Vector2 ApplyRadialDeadzone(Vector2 raw, float deadzone)
        {
            float mag = raw.magnitude;
            if (mag <= deadzone) return Vector2.zero;
            float rescaled = Mathf.Clamp01((mag - deadzone) / Mathf.Max(1f - deadzone, 0.001f));
            return (raw / mag) * rescaled;
        }

        private bool ReadSprintHeld(Vector2 moveInput)
        {
            if (_useExternalInput) return _externalSprint;

            bool kbShift = Keyboard.current != null
                           && (Keyboard.current.leftShiftKey.isPressed || Keyboard.current.rightShiftKey.isPressed);
            var gp = GetActiveGamepad();
            bool gpL1 = gp != null && gp.leftShoulder.isPressed;
            return kbShift || gpL1 || _gamepadSprintToggle;
        }

        private void HandleCrouch(float dt)
        {
            var kb = Keyboard.current;
            var gp = GetActiveGamepad();
            if (_useExternalInput)
            {
                _wantsCrouch = _externalCrouch;
            }
            else if (holdToCrouch)
            {
                _wantsCrouch = (kb != null && (kb.leftCtrlKey.isPressed || kb.cKey.isPressed))
                               || (gp != null && gp.buttonEast.isPressed);
            }
            else if ((kb != null && (kb.leftCtrlKey.wasPressedThisFrame || kb.cKey.wasPressedThisFrame))
                     || (gp != null && gp.buttonEast.wasPressedThisFrame))
            {
                _wantsCrouch = !_wantsCrouch;
            }

            if (_wantsCrouch)
            {
                _isCrouching = true;
            }
            else if (_isCrouching && CanStandUp())
            {
                _isCrouching = false;
            }

            float targetHeight = _isCrouching ? crouchingHeight : standingHeight;
            float newHeight = Mathf.Lerp(_cc.height, targetHeight, dt * crouchTransitionSpeed);
            _cc.height = newHeight;
            _cc.center = new Vector3(0f, newHeight * 0.5f, 0f);
        }

        private bool CanStandUp()
        {
            float radius = _cc.radius * 0.85f;
            Vector3 start = transform.position + Vector3.up * (crouchingHeight * 0.6f);
            float checkDist = standingHeight - crouchingHeight * 0.6f;
            return !Physics.SphereCast(start, radius, Vector3.up, out _, checkDist, groundLayers, QueryTriggerInteraction.Ignore);
        }

        private Vector2 ReadMoveInput()
        {
            if (_useExternalInput)
            {
                _isGamepadMoveInput = false;
                return _externalMoveInput;
            }

            Vector2 kbInput = Vector2.zero;
            var kb = Keyboard.current;
            if (kb != null)
            {
                float x = 0f;
                float y = 0f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) x -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) x += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) y -= 1f;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) y += 1f;
                kbInput = new Vector2(x, y);
                if (kbInput.sqrMagnitude > 1f) kbInput.Normalize();
            }

            Vector2 gpInput = Vector2.zero;
            var gp = GetActiveGamepad();
            if (gp != null)
                gpInput = ApplyRadialDeadzone(gp.leftStick.ReadValue(), stickDeadzone);

            if (gpInput.sqrMagnitude > kbInput.sqrMagnitude)
            {
                _isGamepadMoveInput = true;
                return gpInput;
            }

            _isGamepadMoveInput = false;
            return kbInput;
        }

        private void HandleMovement(float dt)
        {
            Vector2 input = ReadMoveInput();
            float inputMag = Mathf.Clamp01(input.magnitude);
            bool hasInput = inputMag > 0.01f;
            _hasMoveInput = hasInput;

            var gp = GetActiveGamepad();
            if (_useExternalInput || gp == null || _isCrouching || inputMag <= 0.01f)
            {
                _gamepadSprintToggle = false;
            }
            else if (enableL3SprintToggle && gp.leftStickButton.wasPressedThisFrame && inputMag > 0.2f)
            {
                _gamepadSprintToggle = !_gamepadSprintToggle;
            }

            bool shiftHeld = ReadSprintHeld(input);
            bool sprintDirOk = (_isGamepadMoveInput && !strafeFacingCamera) ? inputMag >= 0.5f : input.y >= 0.25f;

            _isSprinting = hasInput && shiftHeld && !_isCrouching && sprintDirOk;

            float camYaw = cameraController != null
                ? cameraController.Yaw
                : (Camera.main != null ? Camera.main.transform.eulerAngles.y : transform.eulerAngles.y);
            Quaternion camYawRot = Quaternion.Euler(0f, camYaw, 0f);

            Vector3 desiredDir = hasInput ? (camYawRot * new Vector3(input.x, 0f, input.y)).normalized : Vector3.zero;

            // Choose gait speed synchronized to Mixamo cycle speeds
            float targetSpeed = 0f;
            if (hasInput)
            {
                if (_isCrouching)
                {
                    targetSpeed = _isGamepadMoveInput
                        ? crouchWalkSpeed * Mathf.Lerp(0.55f, 1f, inputMag)
                        : crouchWalkSpeed;
                }
                else if (shiftHeld)
                {
                    if (_isGamepadMoveInput)
                    {
                        targetSpeed = sprintDirOk
                            ? Mathf.Lerp(runSpeed, sprintSpeed, Mathf.InverseLerp(0.5f, 1f, inputMag))
                            : runSpeed * strafeSpeedMultiplier;
                    }
                    else
                    {
                        targetSpeed = input.y >= 0.25f ? sprintSpeed : runSpeed * strafeSpeedMultiplier;
                    }
                }
                else
                {
                    // Default natural walk / light strafe
                    bool mostlyStrafeOrBack = input.y < -0.2f || Mathf.Abs(input.x) > 0.6f;
                    float baseWalk = mostlyStrafeOrBack ? walkSpeed * strafeSpeedMultiplier : walkSpeed;
                    targetSpeed = _isGamepadMoveInput
                        ? baseWalk * Mathf.Lerp(analogMinWalkMultiplier, 1f, inputMag)
                        : baseWalk;
                }
            }

            Vector3 targetVelocity = desiredDir * targetSpeed;

            // Project along slopes when grounded so character hugs inclines cleanly
            if (_isGrounded && _groundNormal != Vector3.up && hasInput)
            {
                float slopeAngle = Vector3.Angle(Vector3.up, _groundNormal);
                if (slopeAngle <= slopeLimit)
                {
                    targetVelocity = Vector3.ProjectOnPlane(targetVelocity, _groundNormal);
                }
            }

            // Detect release of movement input for TLOU gait-aware stops (RunStop vs WalkStop)
            float currentHorizSpeed = _horizontalVelocity.magnitude;
            if (_isGrounded && !hasInput && _hadMoveInputLastFrame)
            {
                if (currentHorizSpeed >= hardStopSpeedThreshold)
                {
                    _isBraking = true;
                    _brakeTimer = 0.62f;
                    _brakeElapsed = 0f;
                    if (useStopAnimations && animator != null) animator.SetTrigger(HashHardStop);
                }
                else if (currentHorizSpeed >= walkStopSpeedThreshold && !_isCrouching)
                {
                    if (useStopAnimations && animator != null) animator.SetTrigger(HashWalkStop);
                }
            }
            else if (hasInput)
            {
                _isBraking = false;
                _brakeTimer = 0f;
                _brakeElapsed = 0f;
            }
            else if (_isBraking)
            {
                _brakeElapsed += dt;
                _brakeTimer -= dt;
                if (_brakeTimer <= 0f && currentHorizSpeed < 0.25f)
                    _isBraking = false;
            }
            _hadMoveInputLastFrame = hasInput;

            // Accumulate / decay subtle post-sprint breathing exertion
            if (_isSprinting && currentHorizSpeed > 4.8f)
                _postSprintExhale = Mathf.Clamp01(_postSprintExhale + dt * 0.60f);
            else
                _postSprintExhale = Mathf.Clamp01(_postSprintExhale - dt * 0.45f);

            // Detect sharp 180° reversal pivot at run/sprint speed for heavy plant-and-cut turn feel
            _isPivoting = _isGrounded && hasInput && currentHorizSpeed > 3.0f
                          && Vector3.Angle(_horizontalVelocity, desiredDir) > 125f;

            float rate;
            if (_isGrounded)
            {
                if (_isPivoting)
                {
                    rate = pivotDeceleration;
                }
                else if (hasInput)
                {
                    rate = acceleration;
                }
                else if (_isBraking)
                {
                    // Two-stage nonlinear TLOU braking: firm heel plant kills sliding, then soft catch-step settles
                    rate = _brakeElapsed < plantPhaseDuration ? plantDeceleration : catchDeceleration;
                }
                else
                {
                    rate = walkDeceleration;
                }
            }
            else
            {
                // Preserve leap momentum in mid-air with subtle steering control
                rate = hasInput ? airAcceleration : airDeceleration;
            }
            if (!_isLedgeSliding || hasInput)
            {
                _horizontalVelocity = Vector3.MoveTowards(_horizontalVelocity, targetVelocity, rate * dt);
            }

            // Body rotation: speed-scaled turn radius (agile when walking, weighty arcs when sprinting)
            if (hasInput && _isGrounded)
            {
                float targetYaw;
                if (strafeFacingCamera && !_isSprinting)
                {
                    targetYaw = camYaw;
                }
                else
                {
                    targetYaw = Mathf.Atan2(desiredDir.x, desiredDir.z) * Mathf.Rad2Deg;
                }

                float turnTime = Mathf.Lerp(walkTurnSmoothTime, sprintTurnSmoothTime, Mathf.InverseLerp(1.6f, 6.6f, currentHorizSpeed));
                float smoothedYaw = Mathf.SmoothDampAngle(transform.eulerAngles.y, targetYaw, ref _turnVelocity, turnTime);
                transform.rotation = Quaternion.Euler(0f, smoothedYaw, 0f);
            }
            else if (hasInput)
            {
                if (currentHorizSpeed > 2.0f)
                {
                    Vector3 airFaceDir = Vector3.Slerp(_horizontalVelocity.normalized, desiredDir, 0.25f);
                    float targetYaw = Mathf.Atan2(airFaceDir.x, airFaceDir.z) * Mathf.Rad2Deg;
                    float smoothedYaw = Mathf.SmoothDampAngle(transform.eulerAngles.y, targetYaw, ref _turnVelocity, 0.45f, 70f, dt);
                    transform.rotation = Quaternion.Euler(0f, smoothedYaw, 0f);
                }
                else
                {
                    float targetYaw = Mathf.Atan2(desiredDir.x, desiredDir.z) * Mathf.Rad2Deg;
                    float smoothedYaw = Mathf.SmoothDampAngle(transform.eulerAngles.y, targetYaw, ref _turnVelocity, 0.35f, 110f, dt);
                    transform.rotation = Quaternion.Euler(0f, smoothedYaw, 0f);
                }
            }
        }

        private void HandleJumpAndGravity(float dt)
        {
            var gp = GetActiveGamepad();
            bool jumpPressed = _useExternalInput
                ? _externalJumpQueued
                : ((Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                   || (gp != null && gp.buttonSouth.wasPressedThisFrame));
            _externalJumpQueued = false;

            if (jumpPressed)
                _jumpBufferCounter = jumpBufferTime;
            else if (_jumpBufferCounter > 0f)
                _jumpBufferCounter -= dt;

            if (_isGrounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = groundedDownforce;
            }

            bool canCoyoteJump = _timeSinceGrounded <= coyoteTime;
            if (_jumpBufferCounter > 0f && canCoyoteJump && !_isCrouching)
            {
                Vector2 input = ReadMoveInput();
                bool shiftHeld = ReadSprintHeld(input);

                if (_traversal != null && _traversal.TryStartTraversal(input, shiftHeld))
                {
                    _jumpBufferCounter = 0f;
                    _timeSinceGrounded = coyoteTime + 1f;
                    return;
                }

                _jumpBufferCounter = 0f;
                _timeSinceGrounded = coyoteTime + 1f;

                // 3-Tier Directional Jump: Standing vs Walking vs Running/Sprinting

                float currentHorizSpeed = _horizontalVelocity.magnitude;
                float chosenJumpHeight;
                if (input.sqrMagnitude > 0.01f)
                {
                    float camYaw = cameraController != null
                        ? cameraController.Yaw
                        : (Camera.main != null ? Camera.main.transform.eulerAngles.y : transform.eulerAngles.y);
                    Vector3 launchDir = (Quaternion.Euler(0f, camYaw, 0f) * new Vector3(input.x, 0f, input.y)).normalized;

                    float targetLaunchSpeed = shiftHeld
                        ? Mathf.Clamp(Mathf.Max(currentHorizSpeed, runSpeed) * jumpMomentumBoost, runSpeed, sprintSpeed * 1.05f)
                        : Mathf.Max(walkSpeed * 0.9f, Mathf.Lerp(currentHorizSpeed, walkSpeed * 1.12f, 0.55f));

                    // Newtonian momentum-conserving takeoff impulse: faster movement resists abrupt redirection
                    float momentumLock = Mathf.InverseLerp(1.2f, 5.5f, currentHorizSpeed);
                    float maxTakeoffDeltaV = Mathf.Lerp(2.4f, 1.35f, momentumLock);
                    _horizontalVelocity = Vector3.MoveTowards(_horizontalVelocity, launchDir * targetLaunchSpeed, maxTakeoffDeltaV);

                    float alignAngle = currentHorizSpeed > 0.5f ? Vector3.Angle(_horizontalVelocity, launchDir) : 0f;
                    chosenJumpHeight = shiftHeld && alignAngle < 60f ? jumpHeightRun : jumpHeightWalk;

                    // Gently nudge yaw toward the ACTUAL resulting travel direction (never an opposing input)
                    if (_horizontalVelocity.sqrMagnitude > 0.1f)
                    {
                        float velYaw = Mathf.Atan2(_horizontalVelocity.x, _horizontalVelocity.z) * Mathf.Rad2Deg;
                        transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.Euler(0f, velYaw, 0f), 20f);
                    }
                }
                else if (currentHorizSpeed >= 1.2f)
                {
                    // Space pressed with no WASD while still moving: conserve forward momentum (no vertical stop-jump!)
                    _horizontalVelocity *= 0.88f;
                    chosenJumpHeight = Mathf.Lerp(jumpHeightWalk, jumpHeightRun, Mathf.InverseLerp(walkSpeed, runSpeed, currentHorizSpeed));
                }
                else
                {
                    // Truly standing still: crisp vertical hop (hits Jump_Stand)
                    _horizontalVelocity *= 0.35f;
                    chosenJumpHeight = jumpHeightStand;
                }

                // Unified post-velocity Animator variant selection (shared by BOTH input and no-input jumps)
                _turnVelocity = 0f;
                _lastJumpSpeed = _horizontalVelocity.magnitude;
                if (_lastJumpSpeed >= 3.5f)
                {
                    int nextVar = Random.Range(0, 4);
                    if (nextVar == _lastJumpVariant)
                        nextVar = (nextVar + Random.Range(1, 4)) % 4;
                    _lastJumpVariant = nextVar;
                    if (animator != null) animator.SetInteger(HashJumpVariant, nextVar);
                }
                else if (_lastJumpSpeed > 0.6f)
                {
                    int walkFootVar = 1 - _lastWalkJumpFoot;
                    if (animator != null && animator.isHuman)
                    {
                        var lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                        var rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
                        if (lf != null && rf != null)
                        {
                            float diffZ = transform.InverseTransformPoint(lf.position).z - transform.InverseTransformPoint(rf.position).z;
                            // Jump_Walk (mirror=false, var=0) drives RightFoot forward on takeoff; mirror=true (var=1) drives LeftFoot forward.
                            if (Mathf.Abs(diffZ) > 0.04f)
                                walkFootVar = diffZ >= 0f ? 1 : 0;
                        }
                    }
                    _lastWalkJumpFoot = walkFootVar;
                    if (animator != null) animator.SetInteger(HashJumpVariant, walkFootVar);
                }

                _verticalVelocity = Mathf.Sqrt(chosenJumpHeight * -2f * gravity);
                _isGrounded = false;
                _wasGrounded = false;
                _jumpLockTimer = 0.18f;
                if (animator != null)
                {
                    animator.SetFloat(HashJumpSpeed, _lastJumpSpeed);
                    animator.SetTrigger(HashJump);
                }
            }
            else if (jumpPressed && _isCrouching && CanStandUp())
            {
                _wantsCrouch = false;
                _isCrouching = false;
                _jumpBufferCounter = 0f;
            }

            float gravMult = _verticalVelocity < 0f ? fallGravityMultiplier : 1f;
            _verticalVelocity += gravity * gravMult * dt;

            Vector3 motion = _horizontalVelocity;
            motion.y = _verticalVelocity;
            _cc.Move(motion * dt);
        }

        private void UpdateKinematicsTelemetry(float dt)
        {
            float safeDt = Mathf.Max(dt, 0.0001f);
            float yawNow = transform.eulerAngles.y;
            _yawRate = Mathf.DeltaAngle(_prevYaw, yawNow) / safeDt;
            _prevYaw = yawNow;

            _localVelocity = transform.InverseTransformDirection(_horizontalVelocity);
            Vector3 rawAccel = (_localVelocity - _prevLocalVelocity) / safeDt;
            _localAcceleration = Vector3.Lerp(_localAcceleration, rawAccel, Mathf.Clamp01(dt * 12f));
            _prevLocalVelocity = _localVelocity;
        }

        private void UpdateIdleVariations(float dt)
        {
            if (_horizontalVelocity.magnitude > 0.15f || !_isGrounded || _isCrouching)
            {
                _idleTimer = 0f;
                _targetIdleVariant = 0f;
            }
            else
            {
                _idleTimer += dt;
                if (_idleTimer >= _nextIdleVariantTime)
                {
                    _targetIdleVariant = _targetIdleVariant > 0.5f ? 0f : 1f;
                    _idleTimer = 0f;
                    _nextIdleVariantTime = Random.Range(idleVariationMinInterval, idleVariationMaxInterval);
                }
            }

            _currentIdleVariant = Mathf.Lerp(_currentIdleVariant, _targetIdleVariant, dt * 1.5f);
        }

        private void UpdateAnimator(float dt)
        {
            if (animator == null) return;

            Vector3 localVel = transform.InverseTransformDirection(_horizontalVelocity);
            float speed = _horizontalVelocity.magnitude;
            bool isMoving = speed > 0.12f;

            animator.SetFloat(HashMoveX, localVel.x, 0.18f, dt);
            animator.SetFloat(HashMoveY, localVel.z, 0.18f, dt);
            animator.SetFloat(HashSpeed, speed, 0.20f, dt);
            animator.SetFloat(HashGaitSpeed, speed / Mathf.Max(walkSpeed, 0.01f), 0.18f, dt);
            animator.SetFloat(HashVerticalVelocity, _verticalVelocity);
            animator.SetFloat(HashJumpSpeed, _lastJumpSpeed);
            animator.SetFloat(HashAirTime, _airTime);
            animator.SetFloat(HashFallHeight, _fallHeight);
            animator.SetFloat(HashIdleVariant, _currentIdleVariant);

            float camYaw = cameraController != null ? cameraController.Yaw : transform.eulerAngles.y;
            animator.SetFloat(HashTurnAngle, Mathf.DeltaAngle(transform.eulerAngles.y, camYaw), 0.1f, dt);

            animator.SetBool(HashIsGrounded, _isGrounded);
            animator.SetBool(HashIsCrouching, _isCrouching);
            animator.SetBool(HashIsMoving, isMoving);
            animator.SetBool(HashHasInput, _hasMoveInput);
            animator.SetBool(HashIsSprinting, _isSprinting);

            // Gently sync Animator playback speed to actual speed in Locomotion so feet grip the ground cleanly
            var st = animator.GetCurrentAnimatorStateInfo(0);
            if (_isGrounded && st.IsName("Locomotion") && !_isCrouching)
            {
                float targetAnimSpeed = speed > 4.5f
                    ? Mathf.Clamp(speed / 6.6f, 0.84f, 1.02f)
                    : Mathf.Clamp(speed / Mathf.Max(walkSpeed, 0.01f), 0.84f, 1.00f);
                animator.speed = speed < 0.25f ? 1f : Mathf.Lerp(animator.speed, targetAnimSpeed, dt * 8f);
            }
            else
            {
                animator.speed = 1f;
            }
        }
    }
}
