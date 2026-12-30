using UnityEngine;

namespace LostTemple.Environment
{
    /// <summary>
    /// Procedural Humanoid crouch + starter-cord rowing pull animation driver
    /// with a cinematic TLOU2-style low-angle front/3/4 camera.
    /// Runs at DefaultExecutionOrder(120) after Animator, PlayerIKController, and
    /// PlayerBiomechanicsController without modifying any Stage 1 Player scripts.
    /// </summary>
    [DefaultExecutionOrder(120)]
    public class GeneratorPullAnimDriver : MonoBehaviour
    {
        public bool IsActive => _isActive;
        public float PullPhase => _pullT;

        private bool _isActive;
        private bool _holdPhaseForTest;
        private Transform _genTransform;
        private Transform _pullHandle;
        private Vector3 _drumLocalPos;
        private Vector3 _handleRestLocalPos;
        private LineRenderer _cordLine;

        private Animator _animator;
        private CharacterController _cc;
        private MonoBehaviour _playerCtrl;
        private MonoBehaviour _traversalCtrl;

        private Transform _spine;
        private Transform _chest;
        private Transform _rightUpperArm;
        private Transform _rightLowerArm;
        private Transform _rightHand;
        private Transform _head;

        // Cinematic low-angle front camera state
        private Camera _cam;
        private Behaviour _cinemachineBrain;
        private float _savedFov = 52f;
        private bool _camCaptured;
        private Vector3 _camTargetPos;
        private Quaternion _camTargetRot;
        private float _camKick;

        private Vector3 _targetStandPos;
        private Quaternion _targetStandRot;

        private float _poseWeight;
        private float _pullT;
        private int _pullStage; // 0 = idle grip, 1 = yanking back, 2 = recoiling forward
        private float _stageElapsed;
        private float _currentPullDur = 0.20f;
        private float _currentRecoilDur = 0.34f;
        private bool _endAfterRecoil;
        private bool _controlsDisabled;

        private static readonly int HashIsCrouching = Animator.StringToHash("IsCrouching");
        private static readonly int HashSpeed = Animator.StringToHash("Speed");
        private static readonly int HashMoveX = Animator.StringToHash("MoveX");
        private static readonly int HashMoveY = Animator.StringToHash("MoveY");
        private static readonly int HashIsMoving = Animator.StringToHash("IsMoving");
        private static readonly int HashHasInput = Animator.StringToHash("HasInput");
        private static readonly int HashIsSprinting = Animator.StringToHash("IsSprinting");

        private void CacheReferences()
        {
            if (_animator == null) _animator = GetComponentInChildren<Animator>();
            if (_cc == null) _cc = GetComponent<CharacterController>();
            if (_playerCtrl == null) _playerCtrl = GetComponent("ThirdPersonPlayerController") as MonoBehaviour;
            if (_traversalCtrl == null) _traversalCtrl = GetComponent("PlayerTraversalController") as MonoBehaviour;

            if (_animator != null && _animator.isHuman && _rightUpperArm == null)
            {
                _spine = _animator.GetBoneTransform(HumanBodyBones.Spine);
                _chest = _animator.GetBoneTransform(HumanBodyBones.Chest);
                _rightUpperArm = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                _rightLowerArm = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                _rightHand = _animator.GetBoneTransform(HumanBodyBones.RightHand);
                _head = _animator.GetBoneTransform(HumanBodyBones.Head);
            }
        }

        public void BeginInteraction(Transform genTransform, Transform pullHandle, Vector3 drumLocalPos, Vector3 handleRestLocalPos, LineRenderer cordLine)
        {
            CacheReferences();

            _genTransform = genTransform;
            _pullHandle = pullHandle;
            _drumLocalPos = drumLocalPos;
            _handleRestLocalPos = handleRestLocalPos;
            _cordLine = cordLine;
            _isActive = true;
            _holdPhaseForTest = false;
            _endAfterRecoil = false;
            _pullStage = 0;
            _pullT = 0f;
            _camKick = 0f;

            // Align player so RIGHT shoulder (+gen.forward / +Z side) lines up squarely in front of the recoil drum (z = +0.12)
            Vector3 standWorld = _genTransform.TransformPoint(new Vector3(1.68f, 0f, -0.06f));
            standWorld.y = _genTransform.position.y + 0.04f;
            _targetStandPos = standWorld;

            Vector3 lookTarget = _genTransform.TransformPoint(new Vector3(1.10f, 0f, 0.08f));
            Vector3 flatDir = lookTarget - standWorld;
            flatDir.y = 0f;
            if (flatDir.sqrMagnitude < 0.001f) flatDir = -_genTransform.right;
            // Slightly open athletic pull stance (right shoulder rotated ~12 deg open toward camera & starter cord)
            _targetStandRot = Quaternion.LookRotation(flatDir.normalized, Vector3.up) * Quaternion.Euler(0f, -12f, 0f);

            // Exact low-angle hero framing matching user's reference screenshot:
            // Generator louvered side fills bottom-left ~32%, crouched player framed left-of-center against moody sky, spruce framing right
            _camTargetPos = _genTransform.TransformPoint(new Vector3(0.62f, 0.34f, -1.62f));
            _camTargetPos.y = Mathf.Max(_camTargetPos.y, _genTransform.position.y + 0.30f);
            Vector3 camLook = _genTransform.TransformPoint(new Vector3(1.92f, 1.16f, 0.32f));
            _camTargetRot = Quaternion.LookRotation(camLook - _camTargetPos, Vector3.up);

            CaptureAndTakeCamera();
            SetPlayerControlsEnabled(false);
            DriveCrouchAnimator(true);
        }

        public void TriggerPullMotion(bool isFinalIgnition)
        {
            if (!_isActive) return;
            _holdPhaseForTest = false;
            _pullStage = 1;
            _stageElapsed = 0f;
            _currentPullDur = isFinalIgnition ? 0.24f : 0.19f;
            _currentRecoilDur = isFinalIgnition ? 0.36f : 0.32f;
            _endAfterRecoil = isFinalIgnition;
            _camKick = isFinalIgnition ? 0.032f : 0.022f;
        }

        /// <summary>
        /// Helper for deterministic visual verification of peak-yank frames.
        /// </summary>
        public void SetPullPhaseForTest(float phase, bool hold)
        {
            _holdPhaseForTest = hold;
            _pullStage = 0;
            _pullT = Mathf.Clamp01(phase);
        }

        public void EndInteraction()
        {
            if (!_isActive && !_controlsDisabled && !_camCaptured) return;
            _isActive = false;
            _holdPhaseForTest = false;
            _endAfterRecoil = false;
            _pullStage = 0;
            _pullT = 0f;
            _camKick = 0f;

            ResetHandleToRest();
            ReleaseCamera();
            DriveCrouchAnimator(false);
            SetPlayerControlsEnabled(true);
        }

        private void CaptureAndTakeCamera()
        {
            if (_camCaptured) return;
            _cam = Camera.main;
            if (_cam == null) return;
            _savedFov = _cam.fieldOfView;
            _cinemachineBrain = _cam.GetComponent("CinemachineBrain") as Behaviour;
            if (_cinemachineBrain != null) _cinemachineBrain.enabled = false;
            _camCaptured = true;
        }

        private void ReleaseCamera()
        {
            if (!_camCaptured) return;
            if (_cam != null) _cam.fieldOfView = _savedFov;
            if (_cinemachineBrain != null) _cinemachineBrain.enabled = true;
            _camCaptured = false;
        }

        private void OnDisable()
        {
            if (_controlsDisabled)
            {
                DriveCrouchAnimator(false);
                SetPlayerControlsEnabled(true);
            }
            ReleaseCamera();
            ResetHandleToRest();
        }

        private void OnDestroy()
        {
            if (_controlsDisabled)
            {
                DriveCrouchAnimator(false);
                SetPlayerControlsEnabled(true);
            }
            ReleaseCamera();
        }

        private void SetPlayerControlsEnabled(bool enabled)
        {
            if (_playerCtrl != null) _playerCtrl.enabled = enabled;
            if (_traversalCtrl != null) _traversalCtrl.enabled = enabled;
            _controlsDisabled = !enabled;
        }

        private void DriveCrouchAnimator(bool crouching)
        {
            if (_animator == null) return;
            _animator.SetBool(HashIsCrouching, crouching);
            if (crouching)
            {
                _animator.SetFloat(HashSpeed, 0f);
                _animator.SetFloat(HashMoveX, 0f);
                _animator.SetFloat(HashMoveY, 0f);
                _animator.SetBool(HashIsMoving, false);
                _animator.SetBool(HashHasInput, false);
                _animator.SetBool(HashIsSprinting, false);
            }
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (_isActive && _genTransform != null)
            {
                DriveCrouchAnimator(true);

                bool ccWas = _cc != null && _cc.enabled;
                if (ccWas) _cc.enabled = false;
                transform.position = Vector3.Lerp(transform.position, _targetStandPos, 1f - Mathf.Exp(-10f * dt));
                transform.rotation = Quaternion.Slerp(transform.rotation, _targetStandRot, 1f - Mathf.Exp(-11f * dt));
                if (ccWas) _cc.enabled = true;

                _poseWeight = Mathf.MoveTowards(_poseWeight, 1f, dt * 4.5f);
            }
            else
            {
                _poseWeight = Mathf.MoveTowards(_poseWeight, 0f, dt * 4.0f);
            }

            if (_camKick > 0.0001f)
                _camKick = Mathf.MoveTowards(_camKick, 0f, dt * 0.14f);

            if (_holdPhaseForTest) return;

            // Advance starter-cord yank & recoil state machine
            if (_pullStage == 1)
            {
                _stageElapsed += dt;
                float u = Mathf.Clamp01(_stageElapsed / Mathf.Max(_currentPullDur, 0.01f));
                _pullT = 1f - Mathf.Pow(1f - u, 2.5f);
                if (u >= 1f)
                {
                    _pullStage = 2;
                    _stageElapsed = 0f;
                }
            }
            else if (_pullStage == 2)
            {
                _stageElapsed += dt;
                float u = Mathf.Clamp01(_stageElapsed / Mathf.Max(_currentRecoilDur, 0.01f));
                _pullT = 1f - (u * u * (3f - 2f * u));
                if (u >= 1f)
                {
                    _pullT = 0f;
                    _pullStage = 0;
                    if (_endAfterRecoil)
                        EndInteraction();
                }
            }
        }

        private void LateUpdate()
        {
            if (_genTransform == null) return;

            // Smoothly drive low-angle cinematic front/3/4 camera while interacting
            if (_isActive && _camCaptured && _cam != null)
            {
                float dt = Time.deltaTime;
                float k = 1f - Mathf.Exp(-6.5f * dt);
                Vector3 kickOffset = Vector3.zero;
                if (_camKick > 0.0005f)
                {
                    float t = Time.time * 52f;
                    kickOffset = new Vector3(Mathf.Sin(t * 1.1f), Mathf.Cos(t * 1.7f), 0f) * _camKick;
                }
                _cam.transform.position = Vector3.Lerp(_cam.transform.position, _camTargetPos + kickOffset, k);
                _cam.transform.rotation = Quaternion.Slerp(_cam.transform.rotation, _camTargetRot, k);
                _cam.fieldOfView = Mathf.Lerp(_cam.fieldOfView, 52f, k);
            }

            Vector3 drumWorld = _genTransform.TransformPoint(_drumLocalPos);
            Vector3 restWorld = _genTransform.TransformPoint(_handleRestLocalPos);

            if (_poseWeight <= 0.005f || _rightUpperArm == null || _rightLowerArm == null || _rightHand == null)
            {
                if (_pullHandle != null) _pullHandle.position = restWorld;
                UpdateCord(drumWorld, restWorld);
                return;
            }

            // Compact, powerful 44cm rowing pull low past player's RIGHT hip/ribcage (like starting a real generator!)
            Vector3 yankBackDir = _genTransform.right;
            Vector3 yankRightDir = _genTransform.forward;
            Vector3 yankEndWorld = restWorld + yankBackDir * 0.44f + yankRightDir * 0.12f + Vector3.up * -0.04f;
            Vector3 targetHandPos = Vector3.Lerp(restWorld, yankEndWorld, _pullT);

            // Natural upright crouched posture (no awkward chin-in-chest hunch!) with clean rowing twist on yank
            if (_spine != null)
            {
                float pitch = Mathf.Lerp(4f, -8f, _pullT) * _poseWeight;
                float yaw = Mathf.Lerp(-6f, 20f, _pullT) * _poseWeight;
                _spine.localRotation = _spine.localRotation * Quaternion.Euler(pitch, yaw, 0f);
            }
            if (_chest != null)
            {
                float pitch = Mathf.Lerp(4f, -6f, _pullT) * _poseWeight;
                float yaw = Mathf.Lerp(-5f, 16f, _pullT) * _poseWeight;
                _chest.localRotation = _chest.localRotation * Quaternion.Euler(pitch, yaw, 0f);
            }
            if (_head != null)
            {
                _head.localRotation = _head.localRotation * Quaternion.Euler(Mathf.Lerp(4f, -2f, _pullT) * _poseWeight, -8f * _poseWeight * _pullT, 0f);
            }

            // Elbow pole hint low & slightly behind the right ribs for a natural lawnmower/generator pull elbow angle
            Vector3 elbowHint = _rightUpperArm.position
                              - Vector3.up * 0.42f
                              + transform.right * 0.14f
                              - transform.forward * Mathf.Lerp(0.22f, 0.44f, _pullT);
            SolveTwoBoneIK(_rightUpperArm, _rightLowerArm, _rightHand, targetHandPos, elbowHint, _poseWeight);

            // Anchor T-handle slightly forward of wrist pivot so it sits right inside the palm/fingers
            Vector3 palmDir = (_rightHand.position - _rightLowerArm.position);
            palmDir = palmDir.sqrMagnitude > 1e-5f ? palmDir.normalized : -_genTransform.right;
            Vector3 handGripPos = _rightHand.position + palmDir * 0.06f;
            Vector3 actualHandlePos = Vector3.Lerp(restWorld, handGripPos, _poseWeight);
            if (_pullHandle != null) _pullHandle.position = actualHandlePos;
            UpdateCord(drumWorld, actualHandlePos);
        }

        private void ResetHandleToRest()
        {
            if (_genTransform == null) return;
            Vector3 drumWorld = _genTransform.TransformPoint(_drumLocalPos);
            Vector3 restWorld = _genTransform.TransformPoint(_handleRestLocalPos);
            if (_pullHandle != null) _pullHandle.position = restWorld;
            UpdateCord(drumWorld, restWorld);
        }

        private void UpdateCord(Vector3 drumWorld, Vector3 handleWorld)
        {
            if (_cordLine == null) return;
            if (_cordLine.positionCount != 2) _cordLine.positionCount = 2;
            _cordLine.SetPosition(0, drumWorld);
            _cordLine.SetPosition(1, handleWorld);
        }

        private static void SolveTwoBoneIK(Transform root, Transform mid, Transform tip, Vector3 targetPos, Vector3 hintPos, float weight)
        {
            if (weight <= 0.001f) return;

            Quaternion origRootRot = root.rotation;
            Quaternion origMidRot = mid.rotation;

            Vector3 a = root.position;
            Vector3 b = mid.position;
            Vector3 c = tip.position;

            float ab = Vector3.Distance(a, b);
            float bc = Vector3.Distance(b, c);
            if (ab < 0.01f || bc < 0.01f) return;

            Vector3 at = targetPos - a;
            float dist = Mathf.Clamp(at.magnitude, Mathf.Abs(ab - bc) + 0.01f, ab + bc - 0.005f);
            Vector3 atDir = at.sqrMagnitude > 1e-6f ? at.normalized : root.forward;

            float cosAngleA = Mathf.Clamp((ab * ab + dist * dist - bc * bc) / (2f * ab * dist), -1f, 1f);
            float angleA = Mathf.Acos(cosAngleA);

            Vector3 hintVec = hintPos - a;
            Vector3 bendNormal = Vector3.Cross(atDir, hintVec);
            if (bendNormal.sqrMagnitude < 1e-6f) bendNormal = Vector3.Cross(atDir, Vector3.up);
            bendNormal.Normalize();
            Vector3 bendDir = Vector3.Cross(bendNormal, atDir).normalized;

            Vector3 desiredB = a + (atDir * Mathf.Cos(angleA) + bendDir * Mathf.Sin(angleA)) * ab;

            Quaternion rootDelta = Quaternion.FromToRotation((b - a).normalized, (desiredB - a).normalized);
            root.rotation = rootDelta * root.rotation;

            Vector3 bNew = mid.position;
            Vector3 cNew = tip.position;
            Vector3 curFore = (cNew - bNew).normalized;
            Vector3 desFore = (targetPos - bNew).normalized;
            if (curFore.sqrMagnitude > 1e-6f && desFore.sqrMagnitude > 1e-6f)
            {
                Quaternion midDelta = Quaternion.FromToRotation(curFore, desFore);
                mid.rotation = midDelta * mid.rotation;
            }

            if (weight < 0.999f)
            {
                root.rotation = Quaternion.Slerp(origRootRot, root.rotation, weight);
                mid.rotation = Quaternion.Slerp(origMidRot, mid.rotation, weight);
            }
        }
    }
}
