using System;
using UnityEngine;

namespace LostTemple.Character
{
    /// <summary>
    /// GPU-skinned runtime hair momentum and aerodynamics system for Ellie's French braid
    /// and front loose strands. Injects a lightweight virtual bone chain directly into a
    /// runtime clone of the hair mesh (never mutates the FBX asset or Stage 1 Player scripts).
    /// Reacts to linear acceleration, turn whip (centrifugal yaw velocity), run stride,
    /// aerodynamic drag, weather wind (Storm vs Sunny via GraphicsManager), and Perlin flutter.
    /// </summary>
    [DefaultExecutionOrder(200)]
    public class PlayerHairDynamics : MonoBehaviour
    {
        [Header("References (Auto-resolved if empty)")]
        [SerializeField] private SkinnedMeshRenderer hairRenderer;
        [SerializeField] private Animator targetAnimator;

        [Header("Inertia & Momentum")]
        [SerializeField, Range(0f, 3f)] private float inertiaStrength = 1.25f;
        [SerializeField, Range(0f, 3f)] private float turnWhipStrength = 1.65f;
        [SerializeField, Range(0f, 2f)] private float strideSwayStrength = 0.55f;
        [SerializeField] private float maxLinearAccel = 20f;
        [SerializeField] private float maxYawDegPerSec = 340f;

        [Header("Aerodynamics & Wind")]
        [SerializeField, Range(0f, 8f)] private float aeroDrag = 2.1f;
        [SerializeField, Range(0f, 5f)] private float stormWindMultiplier = 1.0f;
        [SerializeField, Range(0f, 2f)] private float sunnyBreezeMultiplier = 1.0f;
        [SerializeField] private Vector3 windDirection = new Vector3(0.85f, -0.05f, 0.52f);
        [SerializeField, Range(0f, 2f)] private float flutterAmplitude = 0.42f;

        [Header("Spring & Physics")]
        [SerializeField, Range(0f, 2f)] private float gravityScale = 0.85f;
        [SerializeField, Range(0.5f, 40f)] private float stiffness = 8.5f;
        [SerializeField, Range(0f, 1f)] private float damping = 0.20f;
        [SerializeField, Range(30f, 720f)] private float maxBoneDegPerSec = 300f;
        [SerializeField, Range(0.5f, 10f)] private float maxTipSpeed = 4.2f;
        [SerializeField] private bool enableColliders = true;

        [Header("Runtime Test Impulse (Optional)")]
        [SerializeField] private Vector3 externalImpulseWorld;

        // Mesh-space bind-pose node definitions for Ellie's elvs_unkempt_french_braid
        // (In MakeHuman FBX local space: Z = up 1.00..1.54, +Y = back, X = left/right)
        // Skullcap extends down to Z ~ 1.30; hanging braid starts cleanly below the nape.
        private static readonly Vector3[] BraidNodesMesh =
        {
            new Vector3(-0.005f, 0.088f, 1.285f), // Braid_0 (nape pivot, below skull)
            new Vector3(-0.005f, 0.095f, 1.200f), // Braid_1 (upper braid)
            new Vector3(-0.005f, 0.094f, 1.115f), // Braid_2 (mid braid)
            new Vector3(-0.002f, 0.086f, 1.035f), // Braid_3 (braid tip)
        };
        private static readonly Vector3 BraidEndTipMesh = new Vector3(-0.001f, 0.083f, 0.990f);

        private static readonly Vector3 StrandLRootMesh = new Vector3(-0.074f, -0.055f, 1.345f);
        private static readonly Vector3 StrandLTipMesh  = new Vector3(-0.076f, -0.068f, 1.245f);
        private static readonly Vector3 StrandRRootMesh = new Vector3( 0.074f, -0.055f, 1.345f);
        private static readonly Vector3 StrandRTipMesh  = new Vector3( 0.076f, -0.068f, 1.245f);

        private struct HairLink
        {
            public Transform bone;
            public Quaternion localRestRot;
            public Quaternion lastLocalRot;  // previous solved local rotation for slew-rate limiting
            public Vector3 localRestDir;     // direction to child tip in bone's rest local frame
            public float segmentLength;      // world-space length to child tip
            public Vector3 worldTip;         // Verlet current tip position
            public Vector3 prevWorldTip;     // Verlet previous tip position
            public float stiffnessMul;
            public float maxConeDeg;
            public float inertiaMul;
            public float windMul;
        }

        private struct BodyCapsule
        {
            public Transform boneA;
            public Transform boneB;
            public float forwardOffsetA;
            public float forwardOffsetB;
            public float upOffsetA;
            public float upOffsetB;
            public float radius;
        }

        private Mesh _clonedMesh;
        private Transform _headBone;
        private Transform _neckBone;
        private Transform _upperChestBone;
        private Transform _chestBone;
        private Transform _spineBone;
        private Transform _leftUpperArmBone;
        private Transform _rightUpperArmBone;
        private Transform[] _virtualBones;

        private HairLink[] _braidLinks;
        private HairLink[] _strandLinks;
        private BodyCapsule[] _backCapsules;
        private BodyCapsule[] _faceCapsules;

        private Vector3 _prevHeadPos;
        private Vector3 _prevHeadVel;
        private Vector3 _smoothedHeadVel;
        private Vector3 _smoothedHeadAccel;
        private float _prevHeadYaw;
        private float _smoothedYawVelRad;
        private float _stridePhase;
        private float _noiseSeed;
        private bool _initialized;

        // Cached debug metrics
        private float _lastTipSwingDeg;
        private float _lastTipLateralDisp;
        private float _lastWindSpeed;
        private float _lastMaxStepDeg;

        public bool IsInitialized => _initialized;
        public int VirtualBoneCount => _virtualBones != null ? _virtualBones.Length : 0;

        public void AddExternalImpulse(Vector3 worldAccel)
        {
            externalImpulseWorld += worldAccel;
        }

        public string GetDebugMetrics()
        {
            if (!_initialized) return "NOT_INITIALIZED";
            Vector3 restTip = GetRestTipWorld(_braidLinks[_braidLinks.Length - 1]);
            Vector3 tipWorld = _braidLinks[_braidLinks.Length - 1].worldTip;
            return $"init=True virtualBones={VirtualBoneCount} tipSwingDeg={_lastTipSwingDeg:F2} tipLatDisp={_lastTipLateralDisp:F4}m maxStepDeg={_lastMaxStepDeg:F2} windSpd={_lastWindSpeed:F2}m/s restTip={restTip} liveTip={tipWorld}";
        }

        private void Start()
        {
            _noiseSeed = UnityEngine.Random.Range(1f, 97f);
            Initialize();
        }

        private void Initialize()
        {
            if (_initialized) return;

            if (targetAnimator == null)
                targetAnimator = GetComponent<Animator>() ?? GetComponentInParent<Animator>() ?? GetComponentInChildren<Animator>();

            if (targetAnimator == null || !targetAnimator.isHuman)
            {
                Debug.LogWarning("[PlayerHairDynamics] Humanoid Animator not found; hair dynamics disabled.");
                return;
            }

            _headBone = targetAnimator.GetBoneTransform(HumanBodyBones.Head);
            _neckBone = targetAnimator.GetBoneTransform(HumanBodyBones.Neck);
            _upperChestBone = targetAnimator.GetBoneTransform(HumanBodyBones.UpperChest);
            _chestBone = targetAnimator.GetBoneTransform(HumanBodyBones.Chest);
            _spineBone = targetAnimator.GetBoneTransform(HumanBodyBones.Spine);
            _leftUpperArmBone = targetAnimator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _rightUpperArmBone = targetAnimator.GetBoneTransform(HumanBodyBones.RightUpperArm);

            if (_headBone == null)
            {
                Debug.LogWarning("[PlayerHairDynamics] Head bone not found on Animator.");
                return;
            }

            if (hairRenderer == null)
                hairRenderer = FindHairRenderer();

            if (hairRenderer == null || hairRenderer.sharedMesh == null)
            {
                Debug.LogWarning("[PlayerHairDynamics] Hair SkinnedMeshRenderer not found.");
                return;
            }

            Mesh srcMesh = hairRenderer.sharedMesh;
            Transform[] origBones = hairRenderer.bones;
            Matrix4x4[] origBindposes = srcMesh.bindposes;

            int headIdx = Array.IndexOf(origBones, _headBone);
            if (headIdx < 0 || headIdx >= origBindposes.Length)
            {
                Debug.LogWarning("[PlayerHairDynamics] Head bone not present in hair renderer bones array.");
                return;
            }

            // Runtime mesh clone (never modifies source FBX asset)
            _clonedMesh = Instantiate(srcMesh);
            _clonedMesh.name = srcMesh.name + "_DynClone";

            // Build virtual bones: 4 braid + 2 front loose strands
            Matrix4x4 headBp = origBindposes[headIdx];
            int origBoneCount = origBones.Length;
            int idxBraid0 = origBoneCount + 0;
            int idxBraid1 = origBoneCount + 1;
            int idxBraid2 = origBoneCount + 2;
            int idxBraid3 = origBoneCount + 3;
            int idxStrandL = origBoneCount + 4;
            int idxStrandR = origBoneCount + 5;

            _virtualBones = new Transform[6];
            var newBones = new Transform[origBoneCount + 6];
            var newBindposes = new Matrix4x4[origBoneCount + 6];
            Array.Copy(origBones, newBones, origBoneCount);
            Array.Copy(origBindposes, newBindposes, origBoneCount);

            // Helper: attach root bone directly under head matching bind pose exactly
            Transform CreateHeadChildBone(string boneName, Vector3 meshPos, out Matrix4x4 bindpose)
            {
                var go = new GameObject(boneName);
                go.layer = _headBone.gameObject.layer;
                Transform tr = go.transform;
                tr.SetParent(_headBone, false);

                Matrix4x4 meshToBone = Matrix4x4.TRS(meshPos, Quaternion.identity, Vector3.one);
                Matrix4x4 localMat = headBp * meshToBone;
                tr.localPosition = localMat.GetColumn(3);
                tr.localRotation = localMat.rotation;
                tr.localScale = Vector3.one;

                bindpose = meshToBone.inverse;
                return tr;
            }

            Transform CreateChainChildBone(string boneName, Transform parent, Vector3 parentMeshPos, Vector3 childMeshPos, out Matrix4x4 bindpose)
            {
                var go = new GameObject(boneName);
                go.layer = parent.gameObject.layer;
                Transform tr = go.transform;
                tr.SetParent(parent, false);
                tr.localPosition = childMeshPos - parentMeshPos;
                tr.localRotation = Quaternion.identity;
                tr.localScale = Vector3.one;

                bindpose = Matrix4x4.TRS(childMeshPos, Quaternion.identity, Vector3.one).inverse;
                return tr;
            }

            _virtualBones[0] = CreateHeadChildBone("HairDyn_Braid_0", BraidNodesMesh[0], out newBindposes[idxBraid0]);
            _virtualBones[1] = CreateChainChildBone("HairDyn_Braid_1", _virtualBones[0], BraidNodesMesh[0], BraidNodesMesh[1], out newBindposes[idxBraid1]);
            _virtualBones[2] = CreateChainChildBone("HairDyn_Braid_2", _virtualBones[1], BraidNodesMesh[1], BraidNodesMesh[2], out newBindposes[idxBraid2]);
            _virtualBones[3] = CreateChainChildBone("HairDyn_Braid_3", _virtualBones[2], BraidNodesMesh[2], BraidNodesMesh[3], out newBindposes[idxBraid3]);
            _virtualBones[4] = CreateHeadChildBone("HairDyn_Strand_L", StrandLRootMesh, out newBindposes[idxStrandL]);
            _virtualBones[5] = CreateHeadChildBone("HairDyn_Strand_R", StrandRRootMesh, out newBindposes[idxStrandR]);

            for (int i = 0; i < 6; i++)
                newBones[origBoneCount + i] = _virtualBones[i];

            // Re-weight cloned mesh vertices smoothly (preserve original weights on skullcap/crown!)
            Vector3[] verts = _clonedMesh.vertices;
            BoneWeight[] origWeights = _clonedMesh.boneWeights;
            BoneWeight[] weights = new BoneWeight[verts.Length];

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                BoneWeight ow = (i < origWeights.Length) ? origWeights[i] : SingleWeight(headIdx);

                // 1. Skullcap & upper crown stay 100% locked to head (fixes MakeHuman spine_03/upperarm_l scalp tearing!)
                if (v.z >= 1.345f)
                {
                    weights[i] = SingleWeight(headIdx);
                    continue;
                }

                // 2. Hanging French braid (strictly back center tube below nape: y >= 0.045, |x| <= 0.046)
                if (v.y >= 0.045f && Mathf.Abs(v.x) <= 0.046f && v.z < 1.310f)
                {
                    if (v.z > BraidNodesMesh[0].z)
                    {
                        float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.310f, BraidNodesMesh[0].z, v.z));
                        weights[i] = TwoWeights(headIdx, 1f - t, idxBraid0, t);
                    }
                    else if (v.z > BraidNodesMesh[1].z)
                    {
                        float t = Mathf.InverseLerp(BraidNodesMesh[0].z, BraidNodesMesh[1].z, v.z);
                        weights[i] = TwoWeights(idxBraid0, 1f - t, idxBraid1, t);
                    }
                    else if (v.z > BraidNodesMesh[2].z)
                    {
                        float t = Mathf.InverseLerp(BraidNodesMesh[1].z, BraidNodesMesh[2].z, v.z);
                        weights[i] = TwoWeights(idxBraid1, 1f - t, idxBraid2, t);
                    }
                    else if (v.z > BraidNodesMesh[3].z)
                    {
                        float t = Mathf.InverseLerp(BraidNodesMesh[2].z, BraidNodesMesh[3].z, v.z);
                        weights[i] = TwoWeights(idxBraid2, 1f - t, idxBraid3, t);
                    }
                    else
                    {
                        weights[i] = SingleWeight(idxBraid3);
                    }
                    continue;
                }

                // 3. Front loose side strands (hanging cheeks/jawline strands only)
                if (v.z < 1.345f && v.y < 0.005f && Mathf.Abs(v.x) >= 0.045f)
                {
                    float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.345f, 1.245f, v.z));
                    int strandIdx = v.x < 0f ? idxStrandL : idxStrandR;
                    weights[i] = TwoWeights(headIdx, 1f - t, strandIdx, t);
                    continue;
                }

                // Everything else (skull sides, nape rim, hair cap) stays 100% locked to head
                weights[i] = SingleWeight(headIdx);
            }

            _clonedMesh.bindposes = newBindposes;
            _clonedMesh.boneWeights = weights;
            hairRenderer.bones = newBones;
            hairRenderer.sharedMesh = _clonedMesh;

            // Expand bounds so swinging braid never frustum-culls
            Bounds lb = _clonedMesh.bounds;
            lb.Expand(0.35f);
            hairRenderer.localBounds = lb;
            hairRenderer.updateWhenOffscreen = false;

            // Initialize braid Verlet links
            _braidLinks = new HairLink[4];
            for (int i = 0; i < 4; i++)
            {
                Transform b = _virtualBones[i];
                Vector3 childWorld = (i < 3)
                    ? _virtualBones[i + 1].position
                    : b.TransformPoint(BraidEndTipMesh - BraidNodesMesh[i]);

                Vector3 delta = childWorld - b.position;
                float len = Mathf.Max(0.04f, delta.magnitude);

                _braidLinks[i] = new HairLink
                {
                    bone = b,
                    localRestRot = b.localRotation,
                    lastLocalRot = b.localRotation,
                    localRestDir = b.InverseTransformDirection(delta.normalized),
                    segmentLength = len,
                    worldTip = childWorld,
                    prevWorldTip = childWorld,
                    stiffnessMul = Mathf.Lerp(1.35f, 0.55f, i / 3f),
                    maxConeDeg = Mathf.Lerp(26f, 38f, i / 3f),
                    inertiaMul = Mathf.Lerp(0.70f, 1.35f, i / 3f),
                    windMul = Mathf.Lerp(0.65f, 1.45f, i / 3f),
                };
            }

            // Initialize front loose strand Verlet links
            _strandLinks = new HairLink[2];
            Vector3[] strandRoots = { StrandLRootMesh, StrandRRootMesh };
            Vector3[] strandTips  = { StrandLTipMesh, StrandRTipMesh };
            for (int i = 0; i < 2; i++)
            {
                Transform b = _virtualBones[4 + i];
                Vector3 tipWorld = b.TransformPoint(strandTips[i] - strandRoots[i]);
                Vector3 delta = tipWorld - b.position;
                float len = Mathf.Max(0.04f, delta.magnitude);

                _strandLinks[i] = new HairLink
                {
                    bone = b,
                    localRestRot = b.localRotation,
                    lastLocalRot = b.localRotation,
                    localRestDir = b.InverseTransformDirection(delta.normalized),
                    segmentLength = len,
                    worldTip = tipWorld,
                    prevWorldTip = tipWorld,
                    stiffnessMul = 1.15f,
                    maxConeDeg = 28f,
                    inertiaMul = 1.1f,
                    windMul = 1.25f,
                };
            }

            BuildBodyColliders();

            _prevHeadPos = _headBone.position;
            _prevHeadVel = Vector3.zero;
            _smoothedHeadVel = Vector3.zero;
            _smoothedHeadAccel = Vector3.zero;
            _prevHeadYaw = GetHeadYaw();
            _smoothedYawVelRad = 0f;
            _initialized = true;
        }

        private void BuildBodyColliders()
        {
            var backList = new System.Collections.Generic.List<BodyCapsule>(5);
            // Tight torso, upper back, neck, and shoulder capsules matching Ellie's actual back surface (Z=-0.068)
            // plus thin braid clearance so the braid drapes naturally along her back without hovering or clipping.
            if (_upperChestBone != null && _neckBone != null)
                backList.Add(new BodyCapsule { boneA = _upperChestBone, boneB = _neckBone, forwardOffsetA = 0.028f, forwardOffsetB = 0.020f, upOffsetA = 0.0f, upOffsetB = -0.01f, radius = 0.100f });
            if (_chestBone != null && _upperChestBone != null)
                backList.Add(new BodyCapsule { boneA = _chestBone, boneB = _upperChestBone, forwardOffsetA = 0.028f, forwardOffsetB = 0.028f, upOffsetA = 0.0f, upOffsetB = 0.0f, radius = 0.098f });
            if (_neckBone != null && _leftUpperArmBone != null)
                backList.Add(new BodyCapsule { boneA = _neckBone, boneB = _leftUpperArmBone, forwardOffsetA = 0.024f, forwardOffsetB = 0.024f, upOffsetA = -0.055f, upOffsetB = -0.01f, radius = 0.082f });
            if (_neckBone != null && _rightUpperArmBone != null)
                backList.Add(new BodyCapsule { boneA = _neckBone, boneB = _rightUpperArmBone, forwardOffsetA = 0.024f, forwardOffsetB = 0.024f, upOffsetA = -0.055f, upOffsetB = -0.01f, radius = 0.082f });
            if (_neckBone != null && _headBone != null)
                backList.Add(new BodyCapsule { boneA = _neckBone, boneB = _headBone, forwardOffsetA = 0.020f, forwardOffsetB = 0.020f, upOffsetA = 0.0f, upOffsetB = -0.02f, radius = 0.068f });

            _backCapsules = backList.ToArray();

            var faceList = new System.Collections.Generic.List<BodyCapsule>(1);
            if (_neckBone != null && _headBone != null)
                faceList.Add(new BodyCapsule { boneA = _neckBone, boneB = _headBone, forwardOffsetA = 0.03f, forwardOffsetB = 0.025f, upOffsetA = 0.03f, upOffsetB = 0.05f, radius = 0.102f });
            else
                faceList.Add(new BodyCapsule { boneA = _headBone, boneB = _headBone, forwardOffsetA = 0.025f, forwardOffsetB = 0.025f, upOffsetA = 0.04f, upOffsetB = 0.05f, radius = 0.102f });
            _faceCapsules = faceList.ToArray();
        }

        private void LateUpdate()
        {
            if (!_initialized) return;
            StepSimulation(Mathf.Clamp(Time.deltaTime, 0.0001f, 0.033f), Time.time);
        }

        public void StepSimulation(float dt, float tNow)
        {
            if (!_initialized) return;
            dt = Mathf.Clamp(dt, 0.0001f, 0.033f);

            // Measure head kinematics with teleport guard
            Vector3 headPos = _headBone.position;
            Vector3 deltaPos = headPos - _prevHeadPos;
            float headYaw = GetHeadYaw();

            if (deltaPos.sqrMagnitude > 4.0f)
            {
                ResetChainPositions();
                _prevHeadPos = headPos;
                _prevHeadVel = Vector3.zero;
                _smoothedHeadVel = Vector3.zero;
                _smoothedHeadAccel = Vector3.zero;
                _prevHeadYaw = headYaw;
                _smoothedYawVelRad = 0f;
                return;
            }

            Vector3 rawHeadVel = deltaPos / dt;
            _smoothedHeadVel = Vector3.Lerp(_smoothedHeadVel, rawHeadVel, 1f - Mathf.Exp(-12f * dt));
            Vector3 rawHeadAccel = (_smoothedHeadVel - _prevHeadVel) / dt;
            rawHeadAccel = Vector3.ClampMagnitude(rawHeadAccel, maxLinearAccel);
            _smoothedHeadAccel = Vector3.Lerp(_smoothedHeadAccel, rawHeadAccel, 1f - Mathf.Exp(-10f * dt));

            float deltaYawDeg = Mathf.DeltaAngle(_prevHeadYaw, headYaw);
            float rawYawVelDeg = Mathf.Clamp(deltaYawDeg / dt, -maxYawDegPerSec, maxYawDegPerSec);
            float targetYawVelRad = rawYawVelDeg * Mathf.Deg2Rad;
            _smoothedYawVelRad = Mathf.Lerp(_smoothedYawVelRad, targetYawVelRad, 1f - Mathf.Exp(-11f * dt));

            _prevHeadPos = headPos;
            _prevHeadVel = _smoothedHeadVel;
            _prevHeadYaw = headYaw;

            // Horizontal speed for run-stride lateral pendulum (capped so fast sprint stays calm)
            Vector3 horizVel = new Vector3(_smoothedHeadVel.x, 0f, _smoothedHeadVel.z);
            float horizSpeed = Mathf.Min(horizVel.magnitude, 6.5f);
            _stridePhase += horizSpeed * 2.1f * dt;
            float strideSway = Mathf.Sin(_stridePhase) * Mathf.Clamp01(horizSpeed / 4.2f) * strideSwayStrength;

            // Read weather mode cleanly without reflection
            bool isStorm = true;
            var gm = LostTemple.Graphics.GraphicsManager.Instance;
            if (gm != null)
                isStorm = gm.CurrentSettings.weatherMode == 0;

            Vector3 windBaseDir = windDirection.sqrMagnitude > 0.001f ? windDirection.normalized : Vector3.right;
            float baseWind = isStorm ? 2.6f * stormWindMultiplier : 0.55f * sunnyBreezeMultiplier;
            float gustAmp = isStorm ? 2.2f * stormWindMultiplier : 0.45f * sunnyBreezeMultiplier;
            float gustNoise = Mathf.PerlinNoise(tNow * (isStorm ? 0.85f : 0.35f) + _noiseSeed, 0.37f);
            float windSpeed = baseWind + (gustNoise * 2f - 0.55f) * gustAmp;
            _lastWindSpeed = Mathf.Max(0f, windSpeed);

            // Slight wind direction meander
            float dirAngle = (Mathf.PerlinNoise(tNow * 0.25f, _noiseSeed + 4.1f) - 0.5f) * 35f;
            Vector3 windVec = Quaternion.AngleAxis(dirAngle, Vector3.up) * windBaseDir * _lastWindSpeed;

            // Consume external impulse (e.g. jump landing or scripted test)
            Vector3 extAccel = externalImpulseWorld;
            externalImpulseWorld = Vector3.zero;

            // Head basis for lateral whip (using low-pass smoothed acceleration/yaw)
            Vector3 headRight = _headBone.right;
            Vector3 gravityVec = new Vector3(0f, -9.81f * gravityScale, 0f);
            Vector3 turnWhipForce = headRight * (_smoothedYawVelRad * turnWhipStrength * 2.8f);
            Vector3 strideForce = headRight * (strideSway * 2.4f);
            _lastMaxStepDeg = 0f;

            // 1. Solve French braid chain (forward-into-body barrier + continuous torso/shoulder capsules)
            for (int i = 0; i < _braidLinks.Length; i++)
            {
                SolveLink(
                    ref _braidLinks[i],
                    dt,
                    tNow,
                    i * 1.73f,
                    gravityVec,
                    _smoothedHeadAccel,
                    turnWhipForce,
                    strideForce,
                    windVec,
                    extAccel,
                    isStorm ? 1.0f : 0.35f,
                    _backCapsules,
                    true
                );
            }

            // Tip metrics relative to the chain's TRUE un-swung direction (first braid root -> rest tip),
            // so total chain swing is accurately reported.
            Vector3 chainRoot = _braidLinks[0].bone.position;
            Quaternion rootRestRot = _braidLinks[0].bone.parent.rotation * _braidLinks[0].localRestRot;
            Vector3 chainRestDir = (rootRestRot * _braidLinks[0].localRestDir).normalized;
            Vector3 chainLiveDir = (_braidLinks[_braidLinks.Length - 1].worldTip - chainRoot).normalized;
            _lastTipSwingDeg = Vector3.Angle(chainRestDir, chainLiveDir);
            Vector3 chainRestTip = chainRoot + chainRestDir * 0.30f;
            _lastTipLateralDisp = Vector3.Dot(_braidLinks[_braidLinks.Length - 1].worldTip - chainRestTip, headRight);

            // 2. Solve front loose strands (lighter, faster flutter)
            for (int i = 0; i < _strandLinks.Length; i++)
            {
                SolveLink(
                    ref _strandLinks[i],
                    dt,
                    tNow,
                    11.3f + i * 2.91f,
                    gravityVec * 0.85f,
                    _smoothedHeadAccel * 1.15f,
                    turnWhipForce * 0.85f,
                    strideForce * 0.5f,
                    windVec * 1.15f,
                    extAccel,
                    isStorm ? 1.25f : 0.45f,
                    _faceCapsules,
                    false
                );
            }
        }

        private void SolveLink(
            ref HairLink link,
            float dt,
            float tNow,
            float phaseOffset,
            Vector3 gravityVec,
            Vector3 headAccel,
            Vector3 turnWhipForce,
            Vector3 strideForce,
            Vector3 windVec,
            Vector3 extAccel,
            float weatherFlutterScale,
            BodyCapsule[] capsules,
            bool blockForwardIntoBody)
        {
            Transform b = link.bone;
            Transform parent = b.parent;
            Vector3 rootPos = b.position;

            // Current rest-pose direction & target position
            Quaternion restWorldRot = parent.rotation * link.localRestRot;
            Vector3 restDir = (restWorldRot * link.localRestDir).normalized;
            Vector3 restTip = rootPos + restDir * link.segmentLength;

            // Verlet velocity with frame-rate independent viscous damping & hard speed cap
            Vector3 vel = Vector3.ClampMagnitude((link.worldTip - link.prevWorldTip) / dt, maxTipSpeed);
            Vector3 dampedVel = vel * Mathf.Exp(-damping * 16f * dt);

            // Subtle low-frequency Perlin aerodynamic flutter
            float nx = Mathf.PerlinNoise(tNow * 2.2f + phaseOffset, _noiseSeed) - 0.5f;
            float ny = Mathf.PerlinNoise(tNow * 2.5f + _noiseSeed, phaseOffset + 3.1f) - 0.5f;
            float nz = Mathf.PerlinNoise(tNow * 2.0f + phaseOffset + 7.2f, _noiseSeed) - 0.5f;
            Vector3 flutter = new Vector3(nx, ny * 0.30f, nz) * (flutterAmplitude * weatherFlutterScale * link.windMul * 2.2f);

            // Accumulate physical forces (clamped to prevent sprint/collision explosions)
            Vector3 springForce = (restTip - link.worldTip) * (stiffness * link.stiffnessMul);
            Vector3 inertiaForce = -headAccel * (inertiaStrength * link.inertiaMul);
            Vector3 aeroForce = (windVec * link.windMul - vel) * aeroDrag;

            Vector3 totalAccel = gravityVec * 0.45f + springForce + inertiaForce + turnWhipForce * link.inertiaMul + strideForce * link.inertiaMul + aeroForce + flutter + extAccel;
            totalAccel = Vector3.ClampMagnitude(totalAccel, 30f);

            Vector3 nextTip = link.worldTip + dampedVel * dt + totalAccel * (dt * dt);
            Vector3 charFwd = targetAnimator.transform.forward;

            Vector3 dir = restDir;
            float effectiveConeDeg = link.maxConeDeg;

            // 2-pass projection: [capsules (tip + midpoint) -> forward barrier -> segment length & cone]
            for (int pass = 0; pass < 2; pass++)
            {
                if (enableColliders && capsules != null)
                    nextTip = ProjectTipOutOfCapsules(rootPos, nextTip, capsules, charFwd, blockForwardIntoBody);

                dir = nextTip - rootPos;
                float dMag = dir.magnitude;
                dir = dMag < 0.0001f ? restDir : dir / dMag;

                // Asymmetric forward-pitch barrier: never allow hanging braid to pitch forward into spine/chest
                if (blockForwardIntoBody)
                {
                    float fwdExcess = Vector3.Dot(dir - restDir, charFwd) - 0.02f;
                    if (fwdExcess > 0f)
                    {
                        dir -= charFwd * fwdExcess;
                        float norm = dir.magnitude;
                        dir = norm > 0.0001f ? dir / norm : restDir;
                    }
                }

                float angle = Vector3.Angle(restDir, dir);
                if (angle > effectiveConeDeg)
                {
                    float allowed = (blockForwardIntoBody && Vector3.Dot(dir, -charFwd) > 0.2f) ? 45f : effectiveConeDeg;
                    if (angle > allowed)
                        dir = Vector3.RotateTowards(restDir, dir, allowed * Mathf.Deg2Rad, 0f).normalized;
                }

                nextTip = rootPos + dir * link.segmentLength;
            }

            // Final safety projection so the length constraint can never pull tip back inside torso/shoulders
            if (enableColliders && capsules != null)
            {
                Vector3 finalTip = ProjectTipOutOfCapsules(rootPos, nextTip, capsules, charFwd, blockForwardIntoBody);
                Vector3 finalDelta = finalTip - rootPos;
                if (finalDelta.sqrMagnitude > 0.000001f)
                {
                    dir = finalDelta.normalized;
                    if (blockForwardIntoBody)
                    {
                        float fwdExcess = Vector3.Dot(dir - restDir, charFwd) - 0.02f;
                        if (fwdExcess > 0f)
                            dir = (dir - charFwd * fwdExcess).normalized;
                    }
                    nextTip = rootPos + dir * link.segmentLength;
                }
            }

            // Aim bone cleanly from rest orientation, then apply local-space angular slew-rate limit
            // so the hair tracks head motion instantly while its own swing stays heavy and never snaps.
            Quaternion deltaRot = Quaternion.FromToRotation(restDir, dir);
            Quaternion targetLocalRot = Quaternion.Inverse(parent.rotation) * (deltaRot * restWorldRot);
            float maxStep = maxBoneDegPerSec * dt;
            float stepDeg = Quaternion.Angle(link.lastLocalRot, targetLocalRot);
            if (stepDeg > _lastMaxStepDeg) _lastMaxStepDeg = Mathf.Min(stepDeg, maxStep);
            link.lastLocalRot = Quaternion.RotateTowards(link.lastLocalRot, targetLocalRot, maxStep);
            b.localRotation = link.lastLocalRot;

            // Keep Verlet tip synced with the slew-clamped bone direction to prevent elastic snap-back
            Vector3 clampedDir = (b.rotation * link.localRestDir).normalized;
            Vector3 clampedTip = rootPos + clampedDir * link.segmentLength;
            link.prevWorldTip = link.worldTip;
            link.worldTip = clampedTip;
        }

        private static Vector3 ProjectTipOutOfCapsules(Vector3 rootPos, Vector3 tip, BodyCapsule[] capsules, Vector3 charFwd, bool checkMidpoint)
        {
            Vector3 result = tip;
            for (int c = 0; c < capsules.Length; c++)
            {
                BodyCapsule cap = capsules[c];
                if (cap.boneA == null || cap.boneB == null) continue;
                Vector3 a = cap.boneA.position + charFwd * cap.forwardOffsetA + Vector3.up * cap.upOffsetA;
                Vector3 b = cap.boneB.position + charFwd * cap.forwardOffsetB + Vector3.up * cap.upOffsetB;

                // Push tip out of capsule
                result = PushPointOutOfCapsule(result, a, b, cap.radius);

                // Gentle midpoint guard only if penetrating deeply (prevents diagonal hovering gap)
                if (checkMidpoint)
                {
                    Vector3 mid = 0.5f * (rootPos + result);
                    Vector3 pushedMid = PushPointOutOfCapsule(mid, a, b, cap.radius * 0.90f);
                    Vector3 correction = pushedMid - mid;
                    if (correction.sqrMagnitude > 0.0000001f)
                        result += correction * 0.6f;
                }
            }
            return result;
        }

        private static Vector3 PushPointOutOfCapsule(Vector3 p, Vector3 a, Vector3 b, float radius)
        {
            Vector3 ab = b - a;
            float abLenSq = ab.sqrMagnitude;
            float t = abLenSq > 0.000001f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / abLenSq) : 0f;
            Vector3 closest = a + ab * t;
            Vector3 diff = p - closest;
            float distSq = diff.sqrMagnitude;
            if (distSq < radius * radius)
            {
                float dist = Mathf.Sqrt(distSq);
                if (dist > 0.0001f)
                    return closest + (diff / dist) * radius;
                return closest + Vector3.back * radius;
            }
            return p;
        }

        private Vector3 GetRestTipWorld(HairLink link)
        {
            Quaternion restWorldRot = link.bone.parent.rotation * link.localRestRot;
            Vector3 restDir = (restWorldRot * link.localRestDir).normalized;
            return link.bone.position + restDir * link.segmentLength;
        }

        private void ResetChainPositions()
        {
            for (int i = 0; i < _braidLinks.Length; i++)
            {
                _braidLinks[i].bone.localRotation = _braidLinks[i].localRestRot;
                _braidLinks[i].lastLocalRot = _braidLinks[i].localRestRot;
                Vector3 rt = GetRestTipWorld(_braidLinks[i]);
                _braidLinks[i].worldTip = rt;
                _braidLinks[i].prevWorldTip = rt;
            }
            for (int i = 0; i < _strandLinks.Length; i++)
            {
                _strandLinks[i].bone.localRotation = _strandLinks[i].localRestRot;
                _strandLinks[i].lastLocalRot = _strandLinks[i].localRestRot;
                Vector3 rt = GetRestTipWorld(_strandLinks[i]);
                _strandLinks[i].worldTip = rt;
                _strandLinks[i].prevWorldTip = rt;
            }
        }

        private float GetHeadYaw()
        {
            Vector3 f = _headBone.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.0001f) return _prevHeadYaw;
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        private SkinnedMeshRenderer FindHairRenderer()
        {
            foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                string n = r.name.ToLowerInvariant();
                if (n.Contains("braid") || n.Contains("hair"))
                    return r;
            }
            return null;
        }

        private static BoneWeight SingleWeight(int idx)
        {
            return new BoneWeight { boneIndex0 = idx, weight0 = 1f };
        }

        private static BoneWeight TwoWeights(int idx0, float w0, int idx1, float w1)
        {
            float sum = w0 + w1;
            if (sum <= 0.0001f) return SingleWeight(idx0);
            w0 /= sum;
            w1 /= sum;
            if (w1 > w0)
                return new BoneWeight { boneIndex0 = idx1, weight0 = w1, boneIndex1 = idx0, weight1 = w0 };
            return new BoneWeight { boneIndex0 = idx0, weight0 = w0, boneIndex1 = idx1, weight1 = w1 };
        }

        private void OnDestroy()
        {
            if (_clonedMesh != null)
            {
                Destroy(_clonedMesh);
                _clonedMesh = null;
            }
            if (_virtualBones != null)
            {
                for (int i = 0; i < _virtualBones.Length; i++)
                {
                    if (_virtualBones[i] != null)
                        Destroy(_virtualBones[i].gameObject);
                }
                _virtualBones = null;
            }
        }
    }
}
