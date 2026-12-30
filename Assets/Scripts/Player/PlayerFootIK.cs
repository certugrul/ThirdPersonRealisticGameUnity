using UnityEngine;

namespace LostTemple.Player
{
    /// <summary>
    /// Native Humanoid OnAnimatorIK Foot Placement & Pelvis Compensation.
    /// Reads pure pre-IK animated foot positions (avoiding the feedback loop of post-solve TwoBoneIK)
    /// and gently plants boots on top of flat floors, stairs, and slopes without sinking or locking legs.
    /// Must reside on the same GameObject as the Animator (Layer 0 IK Pass enabled).
    /// </summary>
    [RequireComponent(typeof(Animator))]
    [DisallowMultipleComponent]
    public class PlayerFootIK : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;
        private PlayerTraversalController _traversal;
        [SerializeField] private LayerMask groundLayers = ~0;
        [SerializeField] private bool enableFootIK = true;
        [SerializeField] private float raycastHeightAboveFoot = 0.50f;
        [SerializeField] private float raycastDistance = 0.90f;
        [SerializeField] private float extraFootClearance = 0.015f;
        [SerializeField] private float maxFootGroundHeight = 0.25f;
        [SerializeField] private float maxPelvisOffset = 0.25f;
        [SerializeField] private float weightLerpSpeed = 14f;
        [SerializeField] private float pelvisLerpSpeed = 10f;

        private float _leftWeight;
        private float _rightWeight;
        private float _currentPelvisOffset;
        private bool _leftHit;
        private bool _rightHit;

        public bool LeftFootGroundedHit => _leftHit;
        public bool RightFootGroundedHit => _rightHit;
        public float LeftFootWeight => _leftWeight;
        public float RightFootWeight => _rightWeight;

        public void SetupReferences(Animator targetAnimator, ThirdPersonPlayerController controller)
        {
            animator = targetAnimator;
            playerController = controller;
        }

        private void Awake()
        {
            if (animator == null)
                animator = GetComponent<Animator>();
            if (playerController == null)
                playerController = GetComponentInParent<ThirdPersonPlayerController>();
            _traversal = GetComponentInParent<PlayerTraversalController>();

            int playerLayer = playerController != null ? playerController.gameObject.layer : gameObject.layer;
            if (playerLayer >= 0 && groundLayers == ~0)
                groundLayers = ~(1 << playerLayer);
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (animator == null || !animator.isHuman || layerIndex != 0) return;

            if (_traversal != null && _traversal.IsTraversing)
            {
                _leftWeight = 0f;
                _rightWeight = 0f;
                _currentPelvisOffset = 0f;
                ApplyZeroIK();

                // Native Humanoid Hand IK pins palms firmly on top of the block during Climb & Vault
                float lw = _traversal.LeftHandIKWeight;
                float rw = _traversal.RightHandIKWeight;
                animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, lw);
                animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
                if (lw > 0.001f) animator.SetIKPosition(AvatarIKGoal.LeftHand, _traversal.LeftHandAnchor);

                animator.SetIKPositionWeight(AvatarIKGoal.RightHand, rw);
                animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);
                if (rw > 0.001f) animator.SetIKPosition(AvatarIKGoal.RightHand, _traversal.RightHandAnchor);
                return;
            }

            // Explicitly release Hand IK when not traversing
            animator.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftHand, 0f);
            animator.SetIKPositionWeight(AvatarIKGoal.RightHand, 0f);
            animator.SetIKRotationWeight(AvatarIKGoal.RightHand, 0f);

            bool grounded = playerController == null || playerController.IsGrounded;
            float speed = playerController != null ? playerController.CurrentSpeed : 0f;
            bool allowIK = enableFootIK && grounded && speed < 4.2f;

            float dt = Time.deltaTime;
            if (!allowIK)
            {
                _leftWeight = Mathf.Lerp(_leftWeight, 0f, dt * weightLerpSpeed);
                _rightWeight = Mathf.Lerp(_rightWeight, 0f, dt * weightLerpSpeed);
                _currentPelvisOffset = Mathf.Lerp(_currentPelvisOffset, 0f, dt * pelvisLerpSpeed);
                ApplyZeroIK();
                return;
            }

            float rootY = playerController != null ? playerController.transform.position.y : transform.position.y;
            float leftBottomOffset = animator.leftFeetBottomHeight + extraFootClearance;
            float rightBottomOffset = animator.rightFeetBottomHeight + extraFootClearance;

            bool lHit = ProbeFoot(AvatarIKGoal.LeftFoot, rootY, leftBottomOffset, out Vector3 lPos, out Quaternion lRot, out float lDelta, out float lTargetW);
            bool rHit = ProbeFoot(AvatarIKGoal.RightFoot, rootY, rightBottomOffset, out Vector3 rPos, out Quaternion rRot, out float rDelta, out float rTargetW);

            _leftHit = lHit;
            _rightHit = rHit;

            // Gently attenuate Foot IK during faster walk/jog so stride stays crisp and snappy
            float speedFactor = speed > 2.0f ? Mathf.Lerp(1f, 0.35f, (speed - 2.0f) / 2.2f) : 1f;
            _leftWeight = Mathf.Lerp(_leftWeight, lHit ? lTargetW * speedFactor : 0f, dt * weightLerpSpeed);
            _rightWeight = Mathf.Lerp(_rightWeight, rHit ? rTargetW * speedFactor : 0f, dt * weightLerpSpeed);

            // Non-cumulative pelvis adjustment relative to the pure animated bodyPosition
            float targetPelvisOffset = 0f;
            if (lHit || rHit)
            {
                float lowest = 0f;
                if (lHit && rHit) lowest = Mathf.Min(lDelta, rDelta);
                else if (lHit) lowest = lDelta;
                else lowest = rDelta;

                targetPelvisOffset = Mathf.Clamp(lowest, -maxPelvisOffset, 0f) * Mathf.Max(_leftWeight, _rightWeight);
            }

            _currentPelvisOffset = Mathf.Lerp(_currentPelvisOffset, targetPelvisOffset, dt * pelvisLerpSpeed);
            Vector3 bodyPos = animator.bodyPosition;
            bodyPos.y += _currentPelvisOffset;
            animator.bodyPosition = bodyPos;

            animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, _leftWeight);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, _leftWeight * 0.85f);
            if (lHit)
            {
                animator.SetIKPosition(AvatarIKGoal.LeftFoot, lPos);
                animator.SetIKRotation(AvatarIKGoal.LeftFoot, lRot);
            }

            animator.SetIKPositionWeight(AvatarIKGoal.RightFoot, _rightWeight);
            animator.SetIKRotationWeight(AvatarIKGoal.RightFoot, _rightWeight * 0.85f);
            if (rHit)
            {
                animator.SetIKPosition(AvatarIKGoal.RightFoot, rPos);
                animator.SetIKRotation(AvatarIKGoal.RightFoot, rRot);
            }
        }

        private bool ProbeFoot(
            AvatarIKGoal goal,
            float rootY,
            float footBottomOffset,
            out Vector3 targetPos,
            out Quaternion targetRot,
            out float pelvisDelta,
            out float contactWeight)
        {
            Vector3 animPos = animator.GetIKPosition(goal);
            Quaternion animRot = animator.GetIKRotation(goal);

            targetPos = animPos;
            targetRot = animRot;
            pelvisDelta = 0f;
            contactWeight = 0f;

            float footLocalY = animPos.y - rootY;
            if (footLocalY > maxFootGroundHeight)
            {
                // Foot is lifted in swing phase — let animation control it cleanly
                return false;
            }

            Vector3 rayOrigin = new Vector3(animPos.x, Mathf.Max(animPos.y, rootY) + raycastHeightAboveFoot, animPos.z);
            if (!Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, raycastHeightAboveFoot + raycastDistance, groundLayers, QueryTriggerInteraction.Ignore))
                return false;

            float groundTopY = hit.point.y + footBottomOffset;
            // Never push a lifted foot down below the animated ground contact; clamp firmly above ground so soles never sink
            float finalY = Mathf.Max(animPos.y, groundTopY);
            float heightDiff = groundTopY - animPos.y;
            if (heightDiff < 0f && heightDiff > -0.18f && footLocalY < 0.08f)
            {
                // Foot is in stance phase over a lower step — plant it smoothly on the step
                finalY = groundTopY;
            }

            targetPos = new Vector3(animPos.x, finalY, animPos.z);
            targetRot = Quaternion.FromToRotation(Vector3.up, hit.normal) * animRot;
            pelvisDelta = hit.point.y - rootY;

            // Fade weight out smoothly as foot lifts from 0.05m -> maxFootGroundHeight
            contactWeight = 1f - Mathf.Clamp01(Mathf.InverseLerp(0.05f, maxFootGroundHeight, footLocalY));
            return true;
        }

        private void ApplyZeroIK()
        {
            animator.SetIKPositionWeight(AvatarIKGoal.LeftFoot, _leftWeight);
            animator.SetIKRotationWeight(AvatarIKGoal.LeftFoot, _leftWeight * 0.85f);
            animator.SetIKPositionWeight(AvatarIKGoal.RightFoot, _rightWeight);
            animator.SetIKRotationWeight(AvatarIKGoal.RightFoot, _rightWeight * 0.85f);
        }
    }
}
