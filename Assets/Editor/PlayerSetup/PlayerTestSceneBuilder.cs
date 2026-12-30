using System.IO;
using System.Linq;
using Cinemachine;
using LostTemple.Player;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace LostTemple.Editor.PlayerSetup
{
    public static class PlayerTestSceneBuilder
    {
        public const string PrefabPath = "Assets/Characters/Player/Prefabs/Player.prefab";
        public const string ScenePath = "Assets/Scenes/PlayerTestScene.unity";
        public const string VolumeProfilePath = "Assets/Characters/Player/PlayerTestVolumeProfile.asset";
        public const string TestMaterialsFolder = "Assets/Characters/Player/TestCourseMaterials";

        [MenuItem("LostTemple/Stage 1/3. Build Player Prefab & HDRP Test Scene")]
        public static void BuildAll()
        {
            CharacterImportConfigurator.EnsureFolder("Assets/Characters/Player/Prefabs");
            CharacterImportConfigurator.EnsureFolder(TestMaterialsFolder);
            CharacterImportConfigurator.EnsureFolder("Assets/Scenes");

            GameObject playerPrefab = BuildPlayerPrefab();
            BuildTestScene(playerPrefab);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[PlayerTestSceneBuilder] Built Player.prefab and PlayerTestScene.unity successfully.");
        }

        public static GameObject BuildPlayerPrefab()
        {
            var modelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterImportConfigurator.ModelPath);
            if (modelAsset == null)
            {
                Debug.LogError($"[PlayerTestSceneBuilder] Character model not found at {CharacterImportConfigurator.ModelPath}");
                return null;
            }

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(PlayerAnimatorBuilder.ControllerPath);
            var avatar = AssetDatabase.LoadAllAssetsAtPath(CharacterImportConfigurator.ModelPath).OfType<Avatar>().FirstOrDefault();

            var root = new GameObject("Player");
            int playerLayer = LayerMask.NameToLayer("Ignore Raycast");
            if (playerLayer >= 0) root.layer = playerLayer;

            // CharacterController
            var cc = root.AddComponent<CharacterController>();
            cc.height = 1.80f;
            cc.radius = 0.34f;
            cc.center = new Vector3(0f, 0.90f, 0f);
            cc.stepOffset = 0.42f;
            cc.slopeLimit = 45f;
            cc.skinWidth = 0.04f;

            // Model child
            var model = (GameObject)PrefabUtility.InstantiatePrefab(modelAsset);
            model.name = "Model";
            model.transform.SetParent(root.transform, false);
            model.transform.localPosition = Vector3.zero;
            model.transform.localRotation = Quaternion.identity;
            SetLayerRecursive(model, root.layer);

            var animator = model.GetComponent<Animator>();
            if (animator == null) animator = model.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.avatar = avatar;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            // Prevent frustum culling of hair / eyelashes / clothing when rotating the camera
            foreach (var smr in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                smr.updateWhenOffscreen = true;
            }

            // Native Humanoid OnAnimatorIK Foot Placement on Model (same GameObject as Animator)
            var footIK = model.AddComponent<PlayerFootIK>();

            // Animation Rigging setup on Model
            var rigBuilder = model.AddComponent<RigBuilder>();
            var rigGo = new GameObject("RigLayer_IK");
            rigGo.transform.SetParent(model.transform, false);
            var rig = rigGo.AddComponent<Rig>();
            rig.weight = 1f;
            rigBuilder.layers.Add(new RigLayer(rig, true));

            // Create Foot IK Constraints (weight 0 so native OnAnimatorIK owns foot placement cleanly without feedback loop)
            var (leftFootIK, lFootTarget, lFootHint) = CreateTwoBoneIK(
                rigGo.transform, "LeftFootIK",
                animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.LeftFoot),
                new Vector3(-0.12f, 0.08f, 0f), new Vector3(-0.12f, 0.48f, 0.55f), 0f);

            var (rightFootIK, rFootTarget, rFootHint) = CreateTwoBoneIK(
                rigGo.transform, "RightFootIK",
                animator.GetBoneTransform(HumanBodyBones.RightUpperLeg),
                animator.GetBoneTransform(HumanBodyBones.RightLowerLeg),
                animator.GetBoneTransform(HumanBodyBones.RightFoot),
                new Vector3(0.12f, 0.08f, 0f), new Vector3(0.12f, 0.48f, 0.55f), 0f);

            // Create Arm IK Constraints (weight 0 by default so locomotion arm swing stays crisp)
            var (leftArmIK, lHandTarget, _) = CreateTwoBoneIK(
                rigGo.transform, "LeftArmIK",
                animator.GetBoneTransform(HumanBodyBones.LeftUpperArm),
                animator.GetBoneTransform(HumanBodyBones.LeftLowerArm),
                animator.GetBoneTransform(HumanBodyBones.LeftHand),
                new Vector3(-0.35f, 1.0f, 0.25f), new Vector3(-0.55f, 1.15f, -0.25f), 0f);

            var (rightArmIK, rHandTarget, _) = CreateTwoBoneIK(
                rigGo.transform, "RightArmIK",
                animator.GetBoneTransform(HumanBodyBones.RightUpperArm),
                animator.GetBoneTransform(HumanBodyBones.RightLowerArm),
                animator.GetBoneTransform(HumanBodyBones.RightHand),
                new Vector3(0.35f, 1.0f, 0.25f), new Vector3(0.55f, 1.15f, -0.25f), 0f);

            // Preserve natural animated palm-down wrist orientation when traversal Hand IK pins hand positions
            var lArmData = leftArmIK.data; lArmData.targetRotationWeight = 0f; leftArmIK.data = lArmData;
            var rArmData = rightArmIK.data; rArmData.targetRotationWeight = 0f; rightArmIK.data = rArmData;

            // Shared Look Target for Head & Upper Body Aim
            var lookTargetGo = new GameObject("LookTarget");
            lookTargetGo.transform.SetParent(rigGo.transform, false);
            lookTargetGo.transform.localPosition = new Vector3(0f, 1.58f, 8f);

            var headAim = CreateMultiAim(
                rigGo.transform, "HeadAim",
                animator.GetBoneTransform(HumanBodyBones.Head),
                lookTargetGo.transform, 0.7f);

            var upperBodyBone = animator.GetBoneTransform(HumanBodyBones.UpperChest)
                                ?? animator.GetBoneTransform(HumanBodyBones.Chest);
            var upperBodyAim = CreateMultiAim(
                rigGo.transform, "UpperBodyAim",
                upperBodyBone,
                lookTargetGo.transform, 0.25f);

            // Camera Pivot (eye level)
            var pivotGo = new GameObject("CameraPivot");
            pivotGo.transform.SetParent(root.transform, false);
            pivotGo.transform.localPosition = new Vector3(0f, 1.58f, 0f);

            // Cinemachine 2 Virtual Camera (TLOU over-the-shoulder)
            var vcamGo = new GameObject("PlayerFollowCamera");
            vcamGo.transform.SetParent(root.transform, false);
            vcamGo.transform.localPosition = new Vector3(0.48f, 1.65f, -2.35f);
            var vcam = vcamGo.AddComponent<CinemachineVirtualCamera>();
            vcam.Follow = pivotGo.transform;
            vcam.LookAt = pivotGo.transform;
            vcam.m_Lens.FieldOfView = 52f;
            vcam.m_Lens.NearClipPlane = 0.1f;
            vcam.m_Lens.FarClipPlane = 1000f;
            vcam.Priority = 10;

            var tpf = vcam.AddCinemachineComponent<Cinemachine3rdPersonFollow>();
            tpf.Damping = new Vector3(0.06f, 0.10f, 0.03f);
            tpf.ShoulderOffset = new Vector3(0.48f, 0f, 0f);
            tpf.VerticalArmLength = 0.08f;
            tpf.CameraSide = 1f; // right shoulder
            tpf.CameraDistance = 2.35f;
            tpf.CameraRadius = 0.24f;
            tpf.CameraCollisionFilter = ~(1 << root.layer);

            // Runtime scripts
            var playerCtrl = root.AddComponent<ThirdPersonPlayerController>();
            var camCtrl = root.AddComponent<ThirdPersonCameraController>();
            var ikCtrl = root.AddComponent<PlayerIKController>();
            var bioCtrl = root.AddComponent<PlayerBiomechanicsController>();
            var feelAudio = root.AddComponent<PlayerFeelAudio>();
            var traversalCtrl = root.AddComponent<PlayerTraversalController>();
            var dualSense = root.AddComponent<DualSenseController>();

            playerCtrl.SetupReferences(animator, camCtrl);
            footIK.SetupReferences(animator, playerCtrl);
            bioCtrl.SetupReferences(animator, playerCtrl);
            feelAudio.SetupReferences(animator, playerCtrl);
            traversalCtrl.SetupReferences(animator, playerCtrl);
            dualSense.SetupReferences(playerCtrl, feelAudio, traversalCtrl);
            camCtrl.SetupReferences(pivotGo.transform, vcam, playerCtrl);
            ikCtrl.SetupReferences(
                animator, playerCtrl, camCtrl, rigBuilder,
                leftFootIK, rightFootIK, lFootTarget, rFootTarget, lFootHint, rFootHint,
                headAim, upperBodyAim, lookTargetGo.transform,
                leftArmIK, rightArmIK, lHandTarget, rHandTarget);

            var prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            Object.DestroyImmediate(root);
            Debug.Log($"[PlayerTestSceneBuilder] Saved Player prefab to {PrefabPath}");
            return prefab;
        }

        public static void BuildTestScene(GameObject playerPrefab)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Main Camera + CinemachineBrain + HDRP Additional Camera Data
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0.48f, 1.65f, -2.35f);
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 1000f;
            cam.fieldOfView = 52f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<CinemachineBrain>();
            var hdCam = camGo.AddComponent<HDAdditionalCameraData>();
            hdCam.antialiasing = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;

            // Directional Sun Light (High Quality HDRP Shadows + Contact Shadows)
            var sunGo = new GameObject("Sun Light");
            sunGo.transform.rotation = Quaternion.Euler(36f, 145f, 0f);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.lightUnit = LightUnit.Lux;
            sun.intensity = 75000f;
            sun.color = new Color(1.0f, 0.96f, 0.90f);
            sun.shadows = LightShadows.Soft;
            var hdSun = sunGo.AddComponent<HDAdditionalLightData>();
            hdSun.EnableShadows(true);
            hdSun.SetShadowResolution(2048);
            hdSun.useContactShadow.useOverride = true;
            hdSun.useContactShadow.@override = true;

            // HDRP Global Volume (Sky, Volumetric Fog, SSR, SSAO, Contact Shadows, ACES, Color Grading)
            var volProfile = CreateOrUpdateVolumeProfile();
            var volGo = new GameObject("Global Volume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = volProfile;

            // PBR Test Course Materials (HDRP/Lit)
            var floorMat = CreateGridMaterial("Mat_TestFloor", new Color(0.32f, 0.34f, 0.36f), new Color(0.24f, 0.25f, 0.27f), 0.22f);
            var stepMat = CreateSolidMaterial("Mat_Steps", new Color(0.42f, 0.41f, 0.39f), 0.20f, 0f);
            var rampMat = CreateSolidMaterial("Mat_Ramp", new Color(0.28f, 0.38f, 0.42f), 0.32f, 0f);
            var wallMat = CreateSolidMaterial("Mat_Wall", new Color(0.48f, 0.46f, 0.44f), 0.14f, 0f);
            var accentMat = CreateSolidMaterial("Mat_Accent", new Color(0.62f, 0.36f, 0.20f), 0.28f, 0.1f);

            var envRoot = new GameObject("TestCourse").transform;

            // 1. Flat reference ground (60m x 60m) with crisp 1m grid to verify zero foot sliding
            var floor = CreateBox(envRoot, "Ground_Flat", new Vector3(0f, -0.25f, 12f), new Vector3(60f, 0.5f, 60f), floorMat);
            floor.isStatic = true;

            // 2. Three staircases with different step heights (0.15m, 0.25m, 0.35m)
            BuildStaircase(envRoot, "Stairs_015m", new Vector3(-8f, 0f, 6f), 2.4f, 0.32f, 0.15f, 10, stepMat);
            BuildStaircase(envRoot, "Stairs_025m", new Vector3(-4.5f, 0f, 6f), 2.4f, 0.35f, 0.25f, 8, stepMat);
            BuildStaircase(envRoot, "Stairs_035m", new Vector3(-1f, 0f, 6f), 2.4f, 0.40f, 0.35f, 6, stepMat);

            // 3. Three sloped ramps (15 deg, 25 deg, 35 deg)
            BuildRamp(envRoot, "Ramp_15deg", new Vector3(3.5f, 0f, 6f), 2.4f, 6f, 15f, rampMat);
            BuildRamp(envRoot, "Ramp_25deg", new Vector3(7.0f, 0f, 6f), 2.4f, 6f, 25f, rampMat);
            BuildRamp(envRoot, "Ramp_35deg", new Vector3(10.5f, 0f, 6f), 2.4f, 6f, 35f, rampMat);

            // 4. Tall walls & L-shaped corner (camera collision test)
            CreateBox(envRoot, "Wall_Back", new Vector3(0f, 2.0f, -6f), new Vector3(12f, 4f, 0.4f), wallMat);
            CreateBox(envRoot, "Wall_L_A", new Vector3(-10f, 2.0f, 0f), new Vector3(0.4f, 4f, 6f), wallMat);
            CreateBox(envRoot, "Wall_L_B", new Vector3(-7.2f, 2.0f, -2.8f), new Vector3(6f, 4f, 0.4f), wallMat);

            // 5. Narrow corridor (1.4m wide — camera tight-space pullback test)
            CreateBox(envRoot, "Corridor_Left", new Vector3(4.3f, 1.8f, -1.0f), new Vector3(0.4f, 3.6f, 7f), wallMat);
            CreateBox(envRoot, "Corridor_Right", new Vector3(6.1f, 1.8f, -1.0f), new Vector3(0.4f, 3.6f, 7f), wallMat);

            // 6. Low crouch-clearance beam (1.45m bottom clearance)
            CreateBox(envRoot, "Crouch_PostL", new Vector3(-3.2f, 1.25f, 1.8f), new Vector3(0.35f, 2.5f, 0.35f), accentMat);
            CreateBox(envRoot, "Crouch_PostR", new Vector3(-1.2f, 1.25f, 1.8f), new Vector3(0.35f, 2.5f, 0.35f), accentMat);
            CreateBox(envRoot, "Crouch_Beam", new Vector3(-2.2f, 1.85f, 1.8f), new Vector3(2.35f, 0.80f, 0.6f), accentMat);

            // 7. Traversal obstacles (Vault Over barrier + Low & High Climb ledges)
            CreateBox(envRoot, "Vault_Barrier", new Vector3(0f, 0.475f, 1.8f), new Vector3(2.6f, 0.95f, 0.45f), accentMat);
            CreateBox(envRoot, "Climb_Ledge_Low", new Vector3(-3.6f, 0.625f, 4.5f), new Vector3(2.4f, 1.25f, 2.2f), stepMat);
            CreateBox(envRoot, "Climb_Ledge_High", new Vector3(-0.6f, 0.925f, 5.2f), new Vector3(2.6f, 1.85f, 2.4f), rampMat);

            // 8. Scattered box & pillar obstacles
            CreateBox(envRoot, "Obstacle_Box1", new Vector3(1.8f, 0.5f, 2.2f), new Vector3(1.2f, 1.0f, 1.2f), accentMat);
            CreateBox(envRoot, "Obstacle_Box2", new Vector3(2.4f, 0.35f, 3.6f), new Vector3(0.9f, 0.7f, 0.9f), stepMat);
            var pillar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pillar.name = "Obstacle_Pillar";
            pillar.transform.SetParent(envRoot, false);
            pillar.transform.position = new Vector3(-6.2f, 1.6f, 1.5f);
            pillar.transform.localScale = new Vector3(0.9f, 1.6f, 0.9f);
            pillar.GetComponent<Renderer>().sharedMaterial = wallMat;

            // Spawn Player Prefab
            if (playerPrefab != null)
            {
                var playerInst = (GameObject)PrefabUtility.InstantiatePrefab(playerPrefab);
                playerInst.transform.position = new Vector3(0f, 0.02f, -1.5f);
                playerInst.transform.rotation = Quaternion.identity;
            }

            EditorSceneManager.SaveScene(scene, ScenePath);

            // Register in Build Settings
            var scenes = EditorBuildSettings.scenes.ToList();
            if (!scenes.Any(s => s.path == ScenePath))
            {
                scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
                EditorBuildSettings.scenes = scenes.ToArray();
            }

            Debug.Log($"[PlayerTestSceneBuilder] Saved HDRP Test Scene to {ScenePath}");
        }

        private static VolumeProfile CreateOrUpdateVolumeProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, VolumeProfilePath);
            }
            profile.components.Clear();

            var visualEnv = profile.Add<VisualEnvironment>(true);
            visualEnv.skyType.Override((int)SkyType.PhysicallyBased);
            visualEnv.skyAmbientMode.Override(SkyAmbientMode.Dynamic);

            var sky = profile.Add<PhysicallyBasedSky>(true);
            sky.active = true;

            var fog = profile.Add<Fog>(true);
            fog.enabled.Override(true);
            fog.enableVolumetricFog.Override(true);
            fog.meanFreePath.Override(120f);
            fog.maximumHeight.Override(45f);

            var ao = profile.Add<ScreenSpaceAmbientOcclusion>(true);
            ao.intensity.Override(1.1f);
            ao.radius.Override(0.8f);
            ao.quality.Override(2);

            var contact = profile.Add<ContactShadows>(true);
            contact.enable.Override(true);
            contact.length.Override(0.18f);
            contact.opacity.Override(0.75f);

            var ssr = profile.Add<ScreenSpaceReflection>(true);
            ssr.enabled.Override(true);

            var exposure = profile.Add<Exposure>(true);
            exposure.mode.Override(ExposureMode.Fixed);
            exposure.fixedExposure.Override(12.8f);

            var tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.Override(TonemappingMode.ACES);

            var colorAdj = profile.Add<ColorAdjustments>(true);
            colorAdj.contrast.Override(8f);
            colorAdj.saturation.Override(-2f); // cinematic grounded TLOU-style grade
            colorAdj.postExposure.Override(0.45f);

            var bloom = profile.Add<Bloom>(true);
            bloom.intensity.Override(0.16f);
            bloom.threshold.Override(1.05f);

            var vignette = profile.Add<Vignette>(true);
            vignette.intensity.Override(0.18f);
            vignette.smoothness.Override(0.42f);

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static (TwoBoneIKConstraint constraint, Transform target, Transform hint) CreateTwoBoneIK(
            Transform parent, string name, Transform root, Transform mid, Transform tip,
            Vector3 defaultTargetPos, Vector3 defaultHintPos, float weight)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var target = new GameObject(name + "_Target").transform;
            target.SetParent(go.transform, false);
            target.position = tip != null ? tip.position : defaultTargetPos;
            target.rotation = tip != null ? tip.rotation : Quaternion.identity;

            var hint = new GameObject(name + "_Hint").transform;
            hint.SetParent(go.transform, false);
            hint.position = mid != null ? mid.position + Vector3.forward * 0.45f : defaultHintPos;

            var c = go.AddComponent<TwoBoneIKConstraint>();
            c.weight = weight;
            var data = c.data;
            data.root = root;
            data.mid = mid;
            data.tip = tip;
            data.target = target;
            data.hint = hint;
            data.targetPositionWeight = 1f;
            data.targetRotationWeight = 1f;
            data.hintWeight = 0.75f;
            data.maintainTargetPositionOffset = false;
            data.maintainTargetRotationOffset = false;
            c.data = data;

            return (c, target, hint);
        }

        private static MultiAimConstraint CreateMultiAim(Transform parent, string name, Transform constrained, Transform target, float weight)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);

            var c = go.AddComponent<MultiAimConstraint>();
            c.weight = weight;
            var data = c.data;
            data.constrainedObject = constrained;
            data.aimAxis = MultiAimConstraintData.Axis.Z;
            data.upAxis = MultiAimConstraintData.Axis.Y;
            data.worldUpType = MultiAimConstraintData.WorldUpType.SceneUp;
            data.maintainOffset = true;
            data.limits = new Vector2(-65f, 65f);
            var sources = new WeightedTransformArray(1);
            sources.Add(new WeightedTransform(target, 1f));
            data.sourceObjects = sources;
            c.data = data;
            return c;
        }

        private static void BuildStaircase(Transform parent, string name, Vector3 origin, float width, float depth, float stepHeight, int count, Material mat)
        {
            var group = new GameObject(name).transform;
            group.SetParent(parent, false);
            group.position = origin;
            for (int i = 0; i < count; i++)
            {
                float h = (i + 1) * stepHeight;
                CreateBox(group, $"Step_{i + 1}", new Vector3(0f, h * 0.5f, i * depth), new Vector3(width, h, depth), mat);
            }
        }

        private static void BuildRamp(Transform parent, string name, Vector3 origin, float width, float length, float angleDeg, Material mat)
        {
            var ramp = CreateBox(parent, name, origin + new Vector3(0f, Mathf.Sin(angleDeg * Mathf.Deg2Rad) * length * 0.5f - 0.1f, Mathf.Cos(angleDeg * Mathf.Deg2Rad) * length * 0.5f), new Vector3(width, 0.25f, length), mat);
            ramp.transform.rotation = Quaternion.Euler(-angleDeg, 0f, 0f);
        }

        private static GameObject CreateBox(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private static Material CreateSolidMaterial(string name, Color color, float smoothness, float metallic)
        {
            string path = $"{TestMaterialsFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("HDRP/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", metallic);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateGridMaterial(string name, Color colorA, Color colorB, float smoothness)
        {
            string texPath = $"{TestMaterialsFolder}/{name}_Grid.png";
            if (!File.Exists(texPath))
            {
                int size = 512;
                var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        bool border = x < 8 || y < 8 || x > size - 8 || y > size - 8;
                        bool checker = ((x / 256) + (y / 256)) % 2 == 0;
                        Color c = border ? colorB * 0.65f : (checker ? colorA : colorB);
                        tex.SetPixel(x, y, c);
                    }
                }
                tex.Apply();
                File.WriteAllBytes(texPath, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(texPath);
            }

            string path = $"{TestMaterialsFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("HDRP/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            var gridTex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            if (gridTex != null)
            {
                mat.SetTexture("_BaseColorMap", gridTex);
                mat.SetTextureScale("_BaseColorMap", new Vector2(30f, 30f));
            }
            mat.SetColor("_BaseColor", Color.white);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", 0f);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            go.layer = layer;
            foreach (Transform t in go.transform)
                SetLayerRecursive(t.gameObject, layer);
        }
    }
}
