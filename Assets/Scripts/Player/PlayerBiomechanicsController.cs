using UnityEngine;

namespace LostTemple.Player
{
    /// <summary>
    /// Per-bone 2nd-order damped harmonic spring biomechanics controller.
    /// Simulates realistic human weight, acceleration lean, hard-stop forward follow-through
    /// with natural backward balance rebound, high-speed turn banking, shoulder lag,
    /// landing pelvis absorption, and horizon-level head stabilization.
    /// Operates cleanly in LateUpdate on top of the Humanoid Animator without fighting root motion.
    /// </summary>
    [DefaultExecutionOrder(200)]
    [DisallowMultipleComponent]
    public class PlayerBiomechanicsController : MonoBehaviour
    {
        private struct Spring1D
        {
            public float Value;
            public float Velocity;

            public float Step(float target, float frequencyHz, float dampingRatio, float dt)
            {
                float omega = frequencyHz * 2f * Mathf.PI;
                float f = 1f + 2f * dt * dampingRatio * omega;
                float oo = omega * omega;
                float hoo = dt * oo;
                float hhoo = dt * hoo;
                float detInv = 1f / (f + hhoo);
                float detX = f * Value + dt * Velocity + hhoo * target;
                float detV = Velocity + hoo * (target - Value);
                Value = detX * detInv;
                Velocity = detV * detInv;
                return Value;
            }

            public void AddImpulse(float impulse)
            {
                Velocity += impulse;
            }
        }

        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;

        [Header("Acceleration & Cruise Lean (Degrees)")]
        [SerializeField] private float cruiseRunLean = 7.5f;
        [SerializeField] private float sprintLean = 11.0f;
        [SerializeField] private float accelLeanGain = 1.45f;
        [SerializeField] private float maxForwardPitch = 16.0f;
        [SerializeField] private float maxBackwardPitch = -38.0f;

        [Header("Hard-Stop Heel-Brake (Smooth Grounded Deceleration)")]
        [SerializeField] private float hardStopPitchImpulse = -38f;
        [SerializeField] private float hardStopPelvisForwardOffset = 0.0f;
        [SerializeField] private float hardStopPelvisDrop = -0.045f;
        [SerializeField] private float hardStopLegBraceAngle = 0.0f;
        [SerializeField] private float spineSpringFreq = 3.2f;
        [SerializeField] private float spineDampingRatio = 0.60f;

        [Header("Pendulum Arm & Hand Follow-Through")]
        [SerializeField] private float armBrakeForwardImpulse = -155f;
        [SerializeField] private float armBrakeSpreadImpulse = 58f;
        [SerializeField] private float armSpringFreq = 2.4f;
        [SerializeField] private float armDampingRatio = 0.44f;
        [SerializeField] private float maxArmSwingDeg = 34f;
        [SerializeField] private float maxArmSpreadDeg = 18f;

        [Header("Living Idle Breathing")]
        [SerializeField] private float idleBreathRate = 0.28f;
        [SerializeField] private float idleBreathChestDeg = 1.15f;

        [Header("Turn Banking (Lateral Roll)")]
        [SerializeField] private float turnRollGain = 0.045f;
        [SerializeField] private float maxTurnRoll = 7.5f;

        [Header("Landing Impact Absorption")]
        [SerializeField] private float maxLandingPelvisDrop = -0.11f;
        [SerializeField] private float pelvisSpringFreq = 4.0f;
        [SerializeField] private float pelvisDampingRatio = 0.62f;

        [Header("Head Stabilization & Shoulders")]
        [SerializeField] [Range(0f, 1f)] private float headCounterStabilize = 0.72f;
        [SerializeField] private float shoulderLagFreq = 2.8f;
        [SerializeField] private float shoulderDampingRatio = 0.56f;

        [Header("Running Jump Arm Variations")]
        [SerializeField] private float jumpArmSpringFreq = 6.0f;
        [SerializeField] private float jumpArmDampingRatio = 0.78f;

        private static readonly int JumpRun0Hash = Animator.StringToHash("JumpRun_0");
        private static readonly int JumpRun1Hash = Animator.StringToHash("JumpRun_1");
        private static readonly int JumpRun2Hash = Animator.StringToHash("JumpRun_2");

        private Transform _hips;
        private Transform _spine;
        private Transform _chest;
        private Transform _upperChest;
        private Transform _neck;
        private Transform _head;
        private Transform _leftShoulder;
        private Transform _rightShoulder;
        private Transform _leftUpperLeg;
        private Transform _rightUpperLeg;
        private Transform _leftUpperArm;
        private Transform _rightUpperArm;
        private Transform _leftLowerArm;
        private Transform _rightLowerArm;

        private Spring1D _spinePitch;
        private Spring1D _spineRoll;
        private Spring1D _pelvisY;
        private Spring1D _pelvisZ;
        private Spring1D _shoulderPitch;
        private Spring1D _legBracePitch;
        private Spring1D _armSwingPitch;
        private Spring1D _armSpreadRoll;
        private Spring1D _jumpArmLeftPitch;
        private Spring1D _jumpArmRightPitch;
        private Spring1D _jumpArmSpread;
        private Spring1D _jumpElbowBend;

        private bool _wasBraking;
        private int _activeJumpArmVariant = -1;
        private PlayerTraversalController _traversal;

        public float CurrentSpinePitch => _spinePitch.Value;
        public float CurrentSpineRoll => _spineRoll.Value;
        public float CurrentPelvisOffsetY => _pelvisY.Value;
        public float CurrentPelvisOffsetZ => _pelvisZ.Value;
        public float CurrentLegBracePitch => _legBracePitch.Value;
        public float CurrentArmSwingPitch => _armSwingPitch.Value;
        public float CurrentArmSpreadRoll => _armSpreadRoll.Value;
        public int ActiveJumpArmVariant => _activeJumpArmVariant;
        public float CurrentJumpArmLeftPitch => _jumpArmLeftPitch.Value;
        public float CurrentJumpArmRightPitch => _jumpArmRightPitch.Value;
        public float CurrentJumpArmSpread => _jumpArmSpread.Value;
        public float CurrentJumpElbowBend => _jumpElbowBend.Value;

        public void SetupReferences(Animator targetAnimator, ThirdPersonPlayerController controller)
        {
            animator = targetAnimator;
            playerController = controller;
        }

        private void Awake()
        {
            if (animator == null)
                animator = GetComponentInChildren<Animator>();
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();
            _traversal = GetComponent<PlayerTraversalController>();

            CacheBones();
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

        private void CacheBones()
        {
            if (animator == null || !animator.isHuman) return;
            _hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            _spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            _chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            _upperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            _neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            _head = animator.GetBoneTransform(HumanBodyBones.Head);
            _leftShoulder = animator.GetBoneTransform(HumanBodyBones.LeftShoulder);
            _rightShoulder = animator.GetBoneTransform(HumanBodyBones.RightShoulder);
            _leftUpperLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            _rightUpperLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            _leftUpperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _leftLowerArm = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            _rightLowerArm = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
        }

        private void HandleLanded(float impactSpeed)
        {
            float normalizedImpact = Mathf.Clamp01(Mathf.InverseLerp(3.5f, 14f, impactSpeed));
            if (normalizedImpact <= 0.05f) return;

            // Weighted knee/pelvis cushion + subtle forward torso follow-through on landing
            _pelvisY.AddImpulse(Mathf.Lerp(-0.45f, -1.65f, normalizedImpact));
            _spinePitch.AddImpulse(Mathf.Lerp(14f, 48f, normalizedImpact));
            _shoulderPitch.AddImpulse(Mathf.Lerp(10f, 32f, normalizedImpact));
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || dt > 0.1f || playerController == null || animator == null || !animator.isHuman)
                return;
            if (_traversal != null && _traversal.IsTraversing)
                return;

            if (_spine == null) CacheBones();

            Vector3 localVel = playerController.LocalVelocity;
            Vector3 localAccel = playerController.LocalAcceleration;
            float speed = playerController.CurrentSpeed;
            bool grounded = playerController.IsGrounded;
            bool braking = playerController.IsBraking;

            // Inject smooth braking torso impulse + natural pendulum arm & hand follow-through
            if (braking && !_wasBraking)
            {
                float brakeScale = Mathf.Clamp01(speed / 6.0f);
                _spinePitch.AddImpulse(hardStopPitchImpulse * brakeScale);
                _shoulderPitch.AddImpulse(hardStopPitchImpulse * 0.72f * brakeScale);
                _pelvisY.AddImpulse(-0.35f * brakeScale);
                _armSwingPitch.AddImpulse(armBrakeForwardImpulse * brakeScale);
                _armSpreadRoll.AddImpulse(armBrakeSpreadImpulse * brakeScale);
            }
            _wasBraking = braking;

            // Compute natural target forward lean from speed + acceleration
            float targetPitch = 0f;
            float targetPelvisZ = 0f;
            float targetPelvisY = 0f;
            float targetLegBrace = 0f;

            if (grounded)
            {
                if (braking)
                {
                    // Soft, grounded backward lean with hips centered over feet
                    targetPelvisZ = hardStopPelvisForwardOffset;
                    targetPelvisY = hardStopPelvisDrop;
                    targetPitch = -8.5f;
                    targetLegBrace = hardStopLegBraceAngle;
                }
                else
                {
                    float speedPitch = speed > 4.8f
                        ? Mathf.Lerp(cruiseRunLean, sprintLean, Mathf.InverseLerp(4.8f, 6.6f, speed))
                        : Mathf.Lerp(0f, cruiseRunLean, Mathf.InverseLerp(1.2f, 4.8f, speed));

                    // Lean into acceleration when starting moving, subtly lean back when decelerating gently
                    float accelPitch = Mathf.Clamp(localAccel.z * accelLeanGain, -3.5f, 4.5f);
                    targetPitch = Mathf.Clamp(speedPitch + accelPitch, maxBackwardPitch, maxForwardPitch);

                    // Living idle breathing so the character never looks like a frozen statue
                    float breathCycle = Mathf.Sin(Time.time * idleBreathRate * 2f * Mathf.PI);
                    if (speed < 0.25f)
                    {
                        targetPitch += breathCycle * idleBreathChestDeg;
                        targetPelvisY += breathCycle * 0.004f;
                    }

                    // Sharp 180° cut pivot hip dip & lean into the cut
                    if (playerController.IsPivoting)
                    {
                        targetPelvisY += -0.052f;
                        targetPitch += 3.5f;
                    }

                    // TLOU post-sprint exhale settle (subtle heavy breathing on chest & relaxed shoulder drop)
                    if (speed < 0.25f && playerController.PostSprintExhale > 0.05f)
                    {
                        float exhale = playerController.PostSprintExhale;
                        float breath = Mathf.Sin(Time.time * 4.5f) * 1.6f * exhale;
                        targetPitch += breath;
                        targetPelvisY += -0.009f * exhale;
                    }
                }
            }
            else
            {
                targetPitch = Mathf.Clamp(localVel.z * 0.55f, -3f, 4.5f);
            }

            // Lateral roll banking during turning
            float speedFactor = grounded ? Mathf.Clamp01(speed / 4.5f) : 0.25f;
            float targetRoll = Mathf.Clamp(-playerController.YawRate * turnRollGain, -maxTurnRoll, maxTurnRoll) * speedFactor;

            // Step 2nd-order harmonic springs
            float pitch = Mathf.Clamp(_spinePitch.Step(targetPitch, spineSpringFreq, spineDampingRatio, dt), maxBackwardPitch, maxForwardPitch);
            float roll = Mathf.Clamp(_spineRoll.Step(targetRoll, 4.2f, 0.72f, dt), -maxTurnRoll, maxTurnRoll);
            float shoulderLag = Mathf.Clamp(_shoulderPitch.Step(pitch * 0.85f, shoulderLagFreq, shoulderDampingRatio, dt), maxBackwardPitch, maxForwardPitch);
            float pelY = Mathf.Clamp(_pelvisY.Step(targetPelvisY, pelvisSpringFreq, pelvisDampingRatio, dt), maxLandingPelvisDrop, 0.04f);
            float pelZ = Mathf.Clamp(_pelvisZ.Step(targetPelvisZ, pelvisSpringFreq, pelvisDampingRatio, dt), -0.04f, 0.22f);
            float legBrace = Mathf.Clamp(_legBracePitch.Step(targetLegBrace, 4.2f, 0.65f, dt), -26f, 6f);

            // Subtle acceleration drag keeps arms weighted during starts/stops even without hard braking
            float targetArmSwing = grounded ? Mathf.Clamp(localAccel.z * 0.85f, -12f, 12f) : -6f;
            float targetArmSpread = braking ? 11f : 0f;
            float armSwing = Mathf.Clamp(_armSwingPitch.Step(targetArmSwing, armSpringFreq, armDampingRatio, dt), -maxArmSwingDeg, maxArmSwingDeg);
            float armSpread = Mathf.Clamp(_armSpreadRoll.Step(targetArmSpread, armSpringFreq * 1.15f, 0.50f, dt), -4f, maxArmSpreadDeg);

            // Apply pelvis counterbalance in character local space
            if (_hips != null && (Mathf.Abs(pelY) > 0.0005f || Mathf.Abs(pelZ) > 0.0005f))
            {
                _hips.position += transform.up * pelY + transform.forward * pelZ;
            }

            // Distribute lean organically across Spine (30%) / Chest (40%) / UpperChest (30%) in character axes
            Vector3 rightAxis = transform.right;
            Vector3 forwardAxis = transform.forward;

            ApplyWorldAxisRotation(_spine, rightAxis, pitch * 0.30f, forwardAxis, roll * 0.30f);
            ApplyWorldAxisRotation(_chest, rightAxis, pitch * 0.40f, forwardAxis, roll * 0.40f);
            ApplyWorldAxisRotation(_upperChest, rightAxis, pitch * 0.30f, forwardAxis, roll * 0.30f);

            // Brace both thighs forward (+Z) around +X (negative angle swings downward leg vectors forward!)
            if (Mathf.Abs(legBrace) > 0.05f)
            {
                ApplyWorldAxisRotation(_leftUpperLeg, rightAxis, legBrace, forwardAxis, 0f);
                ApplyWorldAxisRotation(_rightUpperLeg, rightAxis, legBrace, forwardAxis, 0f);
            }

            // Subtle trailing shoulder follow-through
            float shoulderDelta = (shoulderLag - pitch) * 0.35f;
            if (Mathf.Abs(shoulderDelta) > 0.05f)
            {
                ApplyWorldAxisRotation(_leftShoulder, rightAxis, shoulderDelta, forwardAxis, 0f);
                ApplyWorldAxisRotation(_rightShoulder, rightAxis, shoulderDelta, forwardAxis, 0f);
            }

            // Natural pendulum arm swing & outward balance flare on deceleration / braking
            if (Mathf.Abs(armSwing) > 0.05f || Mathf.Abs(armSpread) > 0.05f)
            {
                // Slight natural asymmetry so arms never swing robotically in unison
                ApplyWorldAxisRotation(_leftUpperArm, rightAxis, armSwing * 1.08f, forwardAxis, -armSpread);
                ApplyWorldAxisRotation(_rightUpperArm, rightAxis, armSwing * 0.92f, forwardAxis, armSpread);
                ApplyWorldAxisRotation(_leftLowerArm, rightAxis, armSwing * 0.45f, forwardAxis, 0f);
                ApplyWorldAxisRotation(_rightLowerArm, rightAxis, armSwing * 0.38f, forwardAxis, 0f);
            }

            // Running jump arm-shape variations (same verified Jump_Run clip, distinct arm silhouettes)
            var activeState = animator.IsInTransition(0)
                ? animator.GetNextAnimatorStateInfo(0)
                : animator.GetCurrentAnimatorStateInfo(0);
            int stateHash = activeState.shortNameHash;

            float targetJumpLeftPitch = 0f;
            float targetJumpRightPitch = 0f;
            float targetJumpSpread = 0f;
            float targetJumpElbow = 0f;

            if (stateHash == JumpRun0Hash)
            {
                _activeJumpArmVariant = 0;
            }
            else if (stateHash == JumpRun1Hash)
            {
                _activeJumpArmVariant = 1;
                targetJumpSpread = 12f;
                targetJumpLeftPitch = -6f;
                targetJumpRightPitch = 8f;
                targetJumpElbow = -10f;
            }
            else if (stateHash == JumpRun2Hash)
            {
                _activeJumpArmVariant = 2;
                targetJumpLeftPitch = -16f;
                targetJumpRightPitch = -10f;
                targetJumpSpread = 6f;
                targetJumpElbow = -14f;
            }
            else
            {
                _activeJumpArmVariant = -1;
            }

            float jumpLeftPitch = _jumpArmLeftPitch.Step(targetJumpLeftPitch, jumpArmSpringFreq, jumpArmDampingRatio, dt);
            float jumpRightPitch = _jumpArmRightPitch.Step(targetJumpRightPitch, jumpArmSpringFreq, jumpArmDampingRatio, dt);
            float jumpSpread = _jumpArmSpread.Step(targetJumpSpread, jumpArmSpringFreq, jumpArmDampingRatio, dt);
            float jumpElbow = _jumpElbowBend.Step(targetJumpElbow, jumpArmSpringFreq, jumpArmDampingRatio, dt);

            if (Mathf.Abs(jumpLeftPitch) > 0.05f || Mathf.Abs(jumpRightPitch) > 0.05f ||
                Mathf.Abs(jumpSpread) > 0.05f || Mathf.Abs(jumpElbow) > 0.05f)
            {
                ApplyWorldAxisRotation(_leftUpperArm, rightAxis, jumpLeftPitch, forwardAxis, -jumpSpread);
                ApplyWorldAxisRotation(_rightUpperArm, rightAxis, jumpRightPitch, forwardAxis, jumpSpread);
                ApplyWorldAxisRotation(_leftLowerArm, rightAxis, jumpElbow, forwardAxis, 0f);
                ApplyWorldAxisRotation(_rightLowerArm, rightAxis, jumpElbow, forwardAxis, 0f);
            }

            // Stabilize Neck & Head so gaze remains calm and level with the horizon
            float counterPitch = -pitch * headCounterStabilize;
            float counterRoll = -roll * headCounterStabilize;
            ApplyWorldAxisRotation(_neck, rightAxis, counterPitch * 0.45f, forwardAxis, counterRoll * 0.45f);
            ApplyWorldAxisRotation(_head, rightAxis, counterPitch * 0.55f, forwardAxis, counterRoll * 0.55f);
        }

        private static void ApplyWorldAxisRotation(Transform bone, Vector3 pitchAxis, float pitchDeg, Vector3 rollAxis, float rollDeg)
        {
            if (bone == null) return;
            if (Mathf.Abs(pitchDeg) > 0.01f)
                bone.rotation = Quaternion.AngleAxis(pitchDeg, pitchAxis) * bone.rotation;
            if (Mathf.Abs(rollDeg) > 0.01f)
                bone.rotation = Quaternion.AngleAxis(rollDeg, rollAxis) * bone.rotation;
        }
    }
}
