using UnityEngine;
using UnityEngine.Animations.Rigging;

namespace LostTemple.Player
{
    /// <summary>
    /// Runtime driver for Unity Animation Rigging constraints:
    /// - Foot IK (Left/Right TwoBoneIKConstraint) with ground raycasts, surface normal alignment & pelvis compensation.
    /// - Head & Upper Body Aim (MultiAimConstraint) tracking the camera look direction within natural anatomical limits.
    /// - Arm TwoBoneIK targets & elbow hints ready for interaction without disrupting locomotion swing.
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerIKController : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;
        [SerializeField] private ThirdPersonCameraController cameraController;
        [SerializeField] private RigBuilder rigBuilder;

        [Header("Foot IK Reference (Driven by OnAnimatorIK)")]
        [SerializeField] private PlayerFootIK footIK;
        [SerializeField] private TwoBoneIKConstraint leftFootIK;
        [SerializeField] private TwoBoneIKConstraint rightFootIK;
        [SerializeField] private Transform leftFootTarget;
        [SerializeField] private Transform rightFootTarget;
        [SerializeField] private Transform leftFootHint;
        [SerializeField] private Transform rightFootHint;

        [Header("Head & Upper Body Aim")]
        [SerializeField] private MultiAimConstraint headAim;
        [SerializeField] private MultiAimConstraint upperBodyAim;
        [SerializeField] private Transform lookTarget;
        [SerializeField] private bool enableLookAim = true;
        [SerializeField] [Range(0f, 1f)] private float maxHeadAimWeight = 0.65f;
        [SerializeField] [Range(0f, 0.5f)] private float maxUpperBodyAimWeight = 0.20f;
        [SerializeField] private float lookDistance = 8f;
        [SerializeField] private float maxLookYawAngle = 72f;
        [SerializeField] private float maxLookPitchAngle = 42f;
        [SerializeField] private float lookLerpSpeed = 7f;

        [Header("Arm IK (Optional Interaction Layer)")]
        [SerializeField] private TwoBoneIKConstraint leftArmIK;
        [SerializeField] private TwoBoneIKConstraint rightArmIK;
        [SerializeField] private Transform leftHandTarget;
        [SerializeField] private Transform rightHandTarget;
        [SerializeField] [Range(0f, 1f)] private float leftArmWeight = 0f;
        [SerializeField] [Range(0f, 1f)] private float rightArmWeight = 0f;

        private Vector3 _smoothedLookPos;

        public bool LeftFootGroundedHit => footIK != null && footIK.LeftFootGroundedHit;
        public bool RightFootGroundedHit => footIK != null && footIK.RightFootGroundedHit;
        public float FootIKWeight => footIK != null ? Mathf.Max(footIK.LeftFootWeight, footIK.RightFootWeight) : 0f;
        public float LeftArmIKWeight => leftArmIK != null ? leftArmIK.weight : 0f;
        public float RightArmIKWeight => rightArmIK != null ? rightArmIK.weight : 0f;

        public void SetTraversalHandIK(Vector3 leftPos, float leftWeight, Vector3 rightPos, float rightWeight)
        {
            leftArmWeight = Mathf.Clamp01(leftWeight);
            rightArmWeight = Mathf.Clamp01(rightWeight);

            if (leftHandTarget != null && leftArmWeight > 0.001f)
                leftHandTarget.position = leftPos;
            if (rightHandTarget != null && rightArmWeight > 0.001f)
                rightHandTarget.position = rightPos;

            if (leftArmIK != null) leftArmIK.weight = leftArmWeight;
            if (rightArmIK != null) rightArmIK.weight = rightArmWeight;
        }

        public void ClearTraversalHandIK()
        {
            leftArmWeight = 0f;
            rightArmWeight = 0f;
            if (leftArmIK != null) leftArmIK.weight = 0f;
            if (rightArmIK != null) rightArmIK.weight = 0f;
        }

        public void SetupReferences(
            Animator targetAnimator,
            ThirdPersonPlayerController controller,
            ThirdPersonCameraController camController,
            RigBuilder builder,
            TwoBoneIKConstraint lFoot, TwoBoneIKConstraint rFoot,
            Transform lFootTarget, Transform rFootTarget,
            Transform lFootHint, Transform rFootHint,
            MultiAimConstraint headConstraint, MultiAimConstraint upperConstraint,
            Transform aimTarget,
            TwoBoneIKConstraint lArm, TwoBoneIKConstraint rArm,
            Transform lHandTarget, Transform rHandTarget)
        {
            animator = targetAnimator;
            playerController = controller;
            cameraController = camController;
            rigBuilder = builder;
            leftFootIK = lFoot;
            rightFootIK = rFoot;
            leftFootTarget = lFootTarget;
            rightFootTarget = rFootTarget;
            leftFootHint = lFootHint;
            rightFootHint = rFootHint;
            headAim = headConstraint;
            upperBodyAim = upperConstraint;
            lookTarget = aimTarget;
            leftArmIK = lArm;
            rightArmIK = rArm;
            leftHandTarget = lHandTarget;
            rightHandTarget = rHandTarget;
        }

        private void Start()
        {
            if (animator == null)
                animator = GetComponentInChildren<Animator>();
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();
            if (cameraController == null)
                cameraController = GetComponent<ThirdPersonCameraController>();
            if (rigBuilder == null)
                rigBuilder = GetComponentInChildren<RigBuilder>();
            if (footIK == null)
                footIK = GetComponentInChildren<PlayerFootIK>();

            // Keep Animation Rigging Foot TwoBoneIK disabled so native OnAnimatorIK owns foot placement cleanly
            if (leftFootIK != null) leftFootIK.weight = 0f;
            if (rightFootIK != null) rightFootIK.weight = 0f;

            // Keep animated palm-down wrist orientation during traversal Hand IK
            if (leftArmIK != null)
            {
                var d = leftArmIK.data;
                d.targetRotationWeight = 0f;
                leftArmIK.data = d;
            }
            if (rightArmIK != null)
            {
                var d = rightArmIK.data;
                d.targetRotationWeight = 0f;
                rightArmIK.data = d;
            }

            if (lookTarget != null)
                _smoothedLookPos = lookTarget.position;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f || animator == null) return;

            if (leftFootIK != null) leftFootIK.weight = 0f;
            if (rightFootIK != null) rightFootIK.weight = 0f;

            UpdateLookAim(dt);
            UpdateArmIK();
        }

        private void UpdateLookAim(float dt)
        {
            if (lookTarget == null) return;

            Transform camTransform = Camera.main != null ? Camera.main.transform : null;
            if (camTransform == null && cameraController != null && cameraController.CameraPivot != null)
                camTransform = cameraController.CameraPivot;

            Vector3 forwardOrigin = transform.position + Vector3.up * 1.55f;
            Vector3 desiredPoint = forwardOrigin + transform.forward * lookDistance;
            float weightFactor = 0f;

            if (enableLookAim && camTransform != null)
            {
                Vector3 camForward = camTransform.forward;
                Vector3 localDir = transform.InverseTransformDirection(camForward);
                float yaw = Mathf.Atan2(localDir.x, localDir.z) * Mathf.Rad2Deg;
                float pitch = Mathf.Asin(Mathf.Clamp(localDir.y, -1f, 1f)) * Mathf.Rad2Deg;

                if (Mathf.Abs(yaw) <= maxLookYawAngle && Mathf.Abs(pitch) <= maxLookPitchAngle)
                {
                    desiredPoint = camTransform.position + camForward * (lookDistance + 3f);
                    weightFactor = 1f - Mathf.Clamp01((Mathf.Abs(yaw) - maxLookYawAngle * 0.65f) / (maxLookYawAngle * 0.35f));
                }
            }

            _smoothedLookPos = Vector3.Lerp(_smoothedLookPos, desiredPoint, dt * lookLerpSpeed);
            lookTarget.position = _smoothedLookPos;

            if (headAim != null)
                headAim.weight = Mathf.Lerp(headAim.weight, maxHeadAimWeight * weightFactor, dt * lookLerpSpeed);
            if (upperBodyAim != null)
                upperBodyAim.weight = Mathf.Lerp(upperBodyAim.weight, maxUpperBodyAimWeight * weightFactor, dt * lookLerpSpeed);
        }

        private void UpdateArmIK()
        {
            if (leftArmIK != null) leftArmIK.weight = leftArmWeight;
            if (rightArmIK != null) rightArmIK.weight = rightArmWeight;
        }
    }
}
