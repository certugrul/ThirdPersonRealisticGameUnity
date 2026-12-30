using UnityEngine;

namespace LostTemple.Player
{
    /// <summary>
    /// Geometry-fitted Vault Over (thin waist-high obstacles) and Climb / Mantle Up (chest-to-head-high ledges).
    /// Triggered contextually from ThirdPersonPlayerController when pressing Space near a valid obstacle.
    /// </summary>
    [DisallowMultipleComponent]
    public class PlayerTraversalController : MonoBehaviour
    {
        public enum TraversalType
        {
            None,
            Vault,
            Climb
        }

        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;
        [SerializeField] private CharacterController characterController;

        [Header("Obstacle Detection")]
        [SerializeField] private LayerMask obstacleLayers = ~0;
        [SerializeField] private float detectDistance = 1.05f;
        [SerializeField] private float minObstacleHeight = 0.50f;
        [SerializeField] private float maxVaultHeight = 1.25f;
        [SerializeField] private float maxVaultDepth = 0.85f;
        [SerializeField] private float maxClimbHeight = 2.15f;

        [Header("Traversal Timing & Feel")]
        [SerializeField] private float vaultDuration = 0.98f;
        [SerializeField] private float climbDurationMin = 1.45f;
        [SerializeField] private float climbDurationMax = 1.90f;
        [SerializeField] private float vaultApexClearance = 0.08f;
        [SerializeField] private float climbStandInset = 0.48f;
        [SerializeField] private float rotationSpeed = 8f;

        private static readonly int HashIsTraversing = Animator.StringToHash("IsTraversing");
        private static readonly int HashVault = Animator.StringToHash("Vault");
        private static readonly int HashClimb = Animator.StringToHash("Climb");

        private TraversalType _activeTraversal = TraversalType.None;
        private bool _isTraversing;
        private bool _exitBlendStarted;
        private float _elapsed;
        private float _duration;
        private float _exitForwardSpeed;
        private Vector3 _startPos;
        private Vector3 _grabPos;
        private Vector3 _apexPos;
        private Vector3 _mantlePos;
        private Vector3 _endPos;
        private Vector3 _leftHandAnchor;
        private Vector3 _rightHandAnchor;
        private float _leftHandIKWeight;
        private float _rightHandIKWeight;
        private Quaternion _targetRot;
        private PlayerIKController _ikController;

        public event System.Action<TraversalType> OnTraversalStarted;
        public event System.Action<TraversalType> OnTraversalCompleted;

        public bool IsTraversing => _isTraversing;
        public TraversalType ActiveTraversal => _activeTraversal;
        public Vector3 LeftHandAnchor => _leftHandAnchor;
        public Vector3 RightHandAnchor => _rightHandAnchor;
        public float LeftHandIKWeight => _leftHandIKWeight;
        public float RightHandIKWeight => _rightHandIKWeight;

        public void SetupReferences(Animator targetAnimator, ThirdPersonPlayerController controller)
        {
            animator = targetAnimator;
            playerController = controller;
            characterController = GetComponent<CharacterController>();
        }

        private void Awake()
        {
            if (animator == null)
                animator = GetComponentInChildren<Animator>();
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();
            if (characterController == null)
                characterController = GetComponent<CharacterController>();
            _ikController = GetComponent<PlayerIKController>();

            int playerLayer = gameObject.layer;
            if (playerLayer >= 0 && obstacleLayers == ~0)
                obstacleLayers = ~(1 << playerLayer);
        }

        private void OnDisable()
        {
            if (_isTraversing)
            {
                _isTraversing = false;
                _activeTraversal = TraversalType.None;
                _leftHandIKWeight = 0f;
                _rightHandIKWeight = 0f;
                if (_ikController != null)
                    _ikController.ClearTraversalHandIK();
                if (characterController != null)
                    characterController.enabled = true;
                if (animator != null)
                    animator.SetBool(HashIsTraversing, false);
            }
        }

        public bool TryStartTraversal(Vector2 moveInput, bool sprintHeld)
        {
            if (_isTraversing) return false;

            Vector3 probeDir = transform.forward;
            if (moveInput.sqrMagnitude > 0.01f)
            {
                float camYaw = Camera.main != null ? Camera.main.transform.eulerAngles.y : transform.eulerAngles.y;
                probeDir = (Quaternion.Euler(0f, camYaw, 0f) * new Vector3(moveInput.x, 0f, moveInput.y)).normalized;
            }
            probeDir.y = 0f;
            if (probeDir.sqrMagnitude < 0.001f) return false;
            probeDir.Normalize();

            // Wall probe: waist height first, then chest height fallback
            if (!TryWallProbe(0.55f, probeDir, out RaycastHit wallHit) &&
                !TryWallProbe(0.95f, probeDir, out wallHit))
            {
                return false;
            }

            if (Mathf.Abs(wallHit.normal.y) >= 0.35f)
                return false;

            // Top ledge probe
            Vector3 topOrigin = wallHit.point - wallHit.normal * 0.25f + Vector3.up * (maxClimbHeight + 0.35f);
            if (!Physics.Raycast(topOrigin, Vector3.down, out RaycastHit topHit, maxClimbHeight + 0.55f, obstacleLayers, QueryTriggerInteraction.Ignore))
                return false;

            float height = topHit.point.y - transform.position.y;
            if (height < minObstacleHeight || height > maxClimbHeight)
                return false;

            Quaternion faceRot = Quaternion.LookRotation(-wallHit.normal, Vector3.up);
            Vector3 ledgeRight = Vector3.Cross(Vector3.up, -wallHit.normal).normalized;
            Vector3 ledgeCenter = new Vector3(wallHit.point.x, topHit.point.y + 0.03f, wallHit.point.z) - wallHit.normal * 0.03f;

            // Check Vault Over for thin waist-high obstacles
            if (height <= maxVaultHeight)
            {
                Vector3 farOrigin = wallHit.point - wallHit.normal * (maxVaultDepth + 0.45f) + Vector3.up * (height + 0.55f);
                if (Physics.Raycast(farOrigin, Vector3.down, out RaycastHit farHit, height + 1.5f, obstacleLayers, QueryTriggerInteraction.Ignore)
                    && farHit.point.y < topHit.point.y - 0.35f
                    && HasStandingClearance(farHit.point))
                {
                    _leftHandAnchor = ledgeCenter;
                    _rightHandAnchor = ledgeCenter;
                    float peakY = topHit.point.y + vaultApexClearance;
                    float controlY = 2f * peakY - 0.5f * (transform.position.y + farHit.point.y);
                    BeginTraversal(
                        TraversalType.Vault,
                        transform.position,
                        new Vector3(topHit.point.x, controlY, topHit.point.z) - wallHit.normal * 0.20f,
                        farHit.point,
                        farHit.point,
                        faceRot,
                        vaultDuration,
                        sprintHeld ? 4.2f : 1.6f);
                    return true;
                }
            }

            // Otherwise try Climb / Mantle Up onto the ledge (strictly outside-the-wall 2-stage L-path)
            Vector3 climbEnd = topHit.point - wallHit.normal * climbStandInset;
            if (!HasStandingClearance(climbEnd))
                return false;

            // Ensure vertical rise path has ceiling clearance
            if (Physics.Raycast(transform.position + Vector3.up * 0.5f, Vector3.up, height + 1.4f, obstacleLayers, QueryTriggerInteraction.Ignore))
                return false;

            _leftHandAnchor = ledgeCenter - ledgeRight * 0.24f;
            _rightHandAnchor = ledgeCenter + ledgeRight * 0.24f;

            // Keep root strictly outside the wall face while bringing shoulders within human arm reach (~0.37m horizontal)
            Vector3 wallOut = new Vector3(wallHit.point.x, 0f, wallHit.point.z) + wallHit.normal * 0.34f;
            _grabPos = new Vector3(wallOut.x, Mathf.Max(transform.position.y, topHit.point.y - 1.48f), wallOut.z);
            Vector3 pushPos = new Vector3(wallOut.x, Mathf.Max(_grabPos.y, topHit.point.y - 0.85f), wallOut.z);
            Vector3 ledgeOutsidePos = new Vector3(wallOut.x, topHit.point.y, wallOut.z);

            float climbDur = Mathf.Lerp(climbDurationMin, climbDurationMax, Mathf.InverseLerp(0.8f, 2.1f, height));
            BeginTraversal(
                TraversalType.Climb,
                transform.position,
                ledgeOutsidePos,
                pushPos,
                climbEnd,
                faceRot,
                climbDur,
                0.6f);
            return true;
        }

        private bool TryWallProbe(float heightOffset, Vector3 probeDir, out RaycastHit hit)
        {
            Vector3 origin = transform.position + Vector3.up * heightOffset;
            return Physics.Raycast(origin, probeDir, out hit, detectDistance, obstacleLayers, QueryTriggerInteraction.Ignore);
        }

        private bool HasStandingClearance(Vector3 footPos)
        {
            Vector3 p1 = footPos + Vector3.up * 0.35f;
            Vector3 p2 = footPos + Vector3.up * 1.55f;
            return !Physics.CheckCapsule(p1, p2, 0.26f, obstacleLayers, QueryTriggerInteraction.Ignore);
        }

        private void BeginTraversal(
            TraversalType type,
            Vector3 startPos,
            Vector3 apexPos,
            Vector3 mantlePos,
            Vector3 endPos,
            Quaternion targetRot,
            float duration,
            float exitForwardSpeed)
        {
            _activeTraversal = type;
            _isTraversing = true;
            _exitBlendStarted = false;
            _elapsed = 0f;
            _duration = Mathf.Max(0.25f, duration);
            _exitForwardSpeed = exitForwardSpeed;
            _startPos = startPos;
            _apexPos = apexPos;
            _mantlePos = mantlePos;
            _endPos = endPos;
            _targetRot = targetRot;

            if (characterController != null)
                characterController.enabled = false;

            if (animator != null)
            {
                animator.SetBool(HashIsTraversing, true);
                animator.SetTrigger(type == TraversalType.Vault ? HashVault : HashClimb);
            }

            OnTraversalStarted?.Invoke(type);
        }

        private void Update()
        {
            if (!_isTraversing) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            _elapsed += dt;
            float t = Mathf.Clamp01(_elapsed / _duration);

            Vector3 pos;
            if (_activeTraversal == TraversalType.Vault)
            {
                // Smooth quadratic Bezier arc over the waist-high barrier
                float s = Mathf.SmoothStep(0f, 1f, t);
                float inv = 1f - s;
                pos = inv * inv * _startPos + 2f * inv * s * _apexPos + s * s * _endPos;

                // Plant left hand firmly on top of the barrier during the vault push-off (driven via native OnAnimatorIK)
                float leftW = 0f;
                if (t >= 0.12f && t < 0.22f)
                    leftW = Mathf.Lerp(0f, 0.90f, (t - 0.12f) / 0.10f);
                else if (t >= 0.22f && t <= 0.45f)
                    leftW = 0.90f;
                else if (t > 0.45f && t <= 0.60f)
                    leftW = Mathf.Lerp(0.90f, 0f, (t - 0.45f) / 0.15f);

                _leftHandIKWeight = leftW;
                _rightHandIKWeight = 0f;
            }
            else
            {
                // Strictly outside-the-wall Climb paced inside human arm reach:
                // 0.00..0.14 jump/reach to grab edge, 0.14..0.56 pull up with both hands pinned on lip,
                // 0.56..0.72 finish rising outside wall as hands lift off, 0.72..1.00 step horizontally onto top.
                const float grabEnd = 0.14f;
                const float pullEnd = 0.56f;
                const float riseEnd = 0.72f;
                const float exitBlendStart = 0.84f;
                if (t < grabEnd)
                {
                    float u = Mathf.SmoothStep(0f, 1f, t / grabEnd);
                    pos = Vector3.Lerp(_startPos, _grabPos, u);
                }
                else if (t < pullEnd)
                {
                    float u = Mathf.SmoothStep(0f, 1f, (t - grabEnd) / (pullEnd - grabEnd));
                    pos = Vector3.Lerp(_grabPos, _mantlePos, u);
                }
                else if (t < riseEnd)
                {
                    float u = Mathf.SmoothStep(0f, 1f, (t - pullEnd) / (riseEnd - pullEnd));
                    pos = Vector3.Lerp(_mantlePos, _apexPos, u);
                }
                else
                {
                    if (t >= exitBlendStart && !_exitBlendStarted)
                    {
                        _exitBlendStarted = true;
                        if (animator != null)
                            animator.SetBool(HashIsTraversing, false);
                    }
                    float u = Mathf.SmoothStep(0f, 1f, (t - riseEnd) / (1f - riseEnd));
                    pos = Vector3.Lerp(_apexPos, _endPos, u);
                }

                // Pin both hands firmly on top of the block lip while pulling the body upward
                float handW = 0f;
                if (t < 0.10f)
                    handW = Mathf.Clamp01(t / 0.10f);
                else if (t <= 0.56f)
                    handW = 1.0f;
                else if (t <= 0.70f)
                    handW = 1f - Mathf.Clamp01((t - 0.56f) / 0.14f);

                _leftHandIKWeight = handW;
                _rightHandIKWeight = handW;
            }

            transform.position = pos;
            transform.rotation = Quaternion.Slerp(transform.rotation, _targetRot, Mathf.Clamp01(dt * rotationSpeed));

            if (t >= 1f)
            {
                CompleteTraversal();
            }
        }

        private void CompleteTraversal()
        {
            transform.position = _endPos;
            transform.rotation = _targetRot;

            _leftHandIKWeight = 0f;
            _rightHandIKWeight = 0f;
            if (_ikController != null)
                _ikController.ClearTraversalHandIK();

            if (characterController != null)
                characterController.enabled = true;

            TraversalType completedType = _activeTraversal;
            _isTraversing = false;
            _activeTraversal = TraversalType.None;

            if (animator != null)
                animator.SetBool(HashIsTraversing, false);

            if (playerController != null)
                playerController.OnTraversalComplete(transform.forward * _exitForwardSpeed);

            OnTraversalCompleted?.Invoke(completedType);
        }
    }
}
