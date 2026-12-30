using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LostTemple.Editor.PlayerSetup
{
    public static class CharacterImportConfigurator
    {
        public const string PlayerRoot = "Assets/Characters/Player";
        public const string ModelPath = PlayerRoot + "/Model/PlayerCharacter.fbx";
        public const string AnimationsFolder = PlayerRoot + "/Animations";
        public const string TexturesFolder = PlayerRoot + "/Textures";
        public const string MaterialsFolder = PlayerRoot + "/Materials";

        private static readonly HashSet<string> LoopingClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Idle",
            "Idle_Variation",
            "Walk_Forward",
            "Walk_Backward",
            "Walk_Left",
            "Walk_Right",
            "Jog",
            "Run",
            "Sprint",
            "Jump_Loop",
            "Fall_Loop",
            "Crouch_Idle",
            "Crouch_Walk"
        };

        private static readonly HashSet<string> JumpTakeoffClips = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Jump_Start",
            "Jump_Stand",
            "Jump_Walk",
            "Jump_Run",
            "Jump_Run_2",
            "Jump_Run_3",
            "Jump_Run_4",
            "Vault_Over",
            "Climb_Up"
        };

        [MenuItem("LostTemple/Stage 1/1. Configure Character & Animations")]
        public static void ConfigureAll()
        {
            EnsureFolder(TexturesFolder);
            EnsureFolder(MaterialsFolder);

            Avatar playerAvatar = ConfigureCharacterModel();
            if (playerAvatar == null || !playerAvatar.isValid || !playerAvatar.isHuman)
            {
                Debug.LogError("[CharacterImportConfigurator] PlayerCharacter Avatar is missing, invalid, or not Humanoid.");
                return;
            }

            ValidateHumanoidBones();
            ConvertCharacterMaterialsToHDRP();
            ConfigureAnimations(playerAvatar);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[CharacterImportConfigurator] Completed Humanoid Rig, HDRP material conversion, and animation import setup.");
        }

        private static Avatar ConfigureCharacterModel()
        {
            if (!File.Exists(ModelPath))
            {
                Debug.LogError($"[CharacterImportConfigurator] Character FBX not found at {ModelPath}");
                return null;
            }

            var importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogError($"[CharacterImportConfigurator] Could not get ModelImporter for {ModelPath}");
                return null;
            }

            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
            importer.materialSearch = ModelImporterMaterialSearch.Local;
            importer.importAnimation = false;
            importer.importBlendShapes = true;
            importer.optimizeGameObjects = false;
            importer.meshCompression = ModelImporterMeshCompression.Off;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.CalculateMikk;

            // Extract embedded textures & materials so we can upgrade them cleanly to HDRP/Lit
            importer.ExtractTextures(TexturesFolder);
            importer.SaveAndReimport();

            AssetDatabase.Refresh();

            // Re-import extracted textures and flag normal maps properly
            foreach (var texGuid in AssetDatabase.FindAssets("t:Texture2D", new[] { TexturesFolder }))
            {
                string texPath = AssetDatabase.GUIDToAssetPath(texGuid);
                string fileName = Path.GetFileNameWithoutExtension(texPath).ToLowerInvariant();
                var texImp = AssetImporter.GetAtPath(texPath) as TextureImporter;
                if (texImp == null) continue;

                bool changed = false;
                if (fileName.Contains("normal") || fileName.Contains("nrm") || fileName.EndsWith("_n"))
                {
                    if (texImp.textureType != TextureImporterType.NormalMap)
                    {
                        texImp.textureType = TextureImporterType.NormalMap;
                        changed = true;
                    }
                }
                if (texImp.maxTextureSize < 2048)
                {
                    texImp.maxTextureSize = 2048;
                    changed = true;
                }
                if (changed) texImp.SaveAndReimport();
            }

            // Extract materials if embedded
            var subAssets = AssetDatabase.LoadAllAssetsAtPath(ModelPath);
            foreach (var obj in subAssets)
            {
                if (obj is Material mat)
                {
                    string targetMatPath = $"{MaterialsFolder}/{mat.name}.mat";
                    if (!File.Exists(targetMatPath))
                    {
                        AssetDatabase.ExtractAsset(obj, targetMatPath);
                    }
                }
            }

            importer.SaveAndReimport();
            AssetDatabase.Refresh();

            var avatar = AssetDatabase.LoadAllAssetsAtPath(ModelPath).OfType<Avatar>().FirstOrDefault();
            Debug.Log($"[CharacterImportConfigurator] Loaded Avatar: {(avatar != null ? avatar.name : "NULL")} | valid={avatar?.isValid} | human={avatar?.isHuman}");
            return avatar;
        }

        private static void ConvertCharacterMaterialsToHDRP()
        {
            Shader hdrpLit = Shader.Find("HDRP/Lit");
            if (hdrpLit == null)
            {
                Debug.LogError("[CharacterImportConfigurator] Shader 'HDRP/Lit' not found.");
                return;
            }

            var matGuids = new HashSet<string>(AssetDatabase.FindAssets("t:Material", new[] { MaterialsFolder, PlayerRoot + "/Model" }));
            foreach (var guid in matGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) continue;

                Texture baseTex = GetFirstTexture(mat, "_BaseColorMap", "_MainTex", "_BaseMap", "_Albedo");
                Texture normalTex = GetFirstTexture(mat, "_NormalMap", "_BumpMap");
                Texture glossTex = GetFirstTexture(mat, "_MaskMap", "_MetallicGlossMap", "_SpecGlossMap");
                Color baseColor = mat.HasProperty("_BaseColor")
                    ? mat.GetColor("_BaseColor")
                    : (mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white);

                string lowerName = mat.name.ToLowerInvariant();
                bool isSkin = lowerName.Contains("body") || lowerName.Contains("skin") || lowerName.Contains("face") || lowerName.Contains("head") || lowerName.Contains("hand");
                bool isHair = lowerName.Contains("hair") || lowerName.Contains("eyebrow") || lowerName.Contains("eyelash") || lowerName.Contains("beard");
                bool isEye = lowerName.Contains("eye") && !isHair;
                bool isShoe = lowerName.Contains("shoe") || lowerName.Contains("boot") || lowerName.Contains("leather");

                mat.shader = hdrpLit;
                mat.SetColor("_BaseColor", baseColor);
                if (baseTex != null) mat.SetTexture("_BaseColorMap", baseTex);
                if (normalTex != null)
                {
                    mat.SetTexture("_NormalMap", normalTex);
                    mat.SetFloat("_NormalScale", isSkin ? 0.85f : 1.0f);
                    mat.EnableKeyword("_NORMALMAP");
                }
                if (glossTex != null && !isSkin)
                {
                    mat.SetTexture("_MaskMap", glossTex);
                }

                // Physically plausible PBR defaults per material category
                mat.SetFloat("_Metallic", 0.0f);
                if (isEye)
                {
                    mat.SetFloat("_Smoothness", 0.92f);
                }
                else if (isSkin)
                {
                    mat.SetFloat("_Smoothness", 0.42f);
                }
                else if (isHair)
                {
                    mat.SetFloat("_SurfaceType", 0f);
                    mat.SetFloat("_Smoothness", 0.28f);
                    mat.SetFloat("_AlphaCutoffEnable", 1f);
                    mat.SetFloat("_AlphaCutoff", 0.12f);
                    mat.SetFloat("_DoubleSidedEnable", 1f);
                    mat.EnableKeyword("_ALPHATEST_ON");
                    mat.EnableKeyword("_DOUBLESIDED_ON");
                }
                else if (isShoe)
                {
                    mat.SetFloat("_Smoothness", 0.36f);
                }
                else
                {
                    // Fabric / clothing
                    mat.SetFloat("_Smoothness", 0.20f);
                }

                UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(mat);
                EditorUtility.SetDirty(mat);
                Debug.Log($"[CharacterImportConfigurator] Converted material '{mat.name}' to HDRP/Lit (skin={isSkin}, hair={isHair}, eye={isEye}, shoe={isShoe}).");
            }
        }

        private static void ConfigureAnimations(Avatar playerAvatar)
        {
            if (!Directory.Exists(AnimationsFolder))
            {
                Debug.LogWarning($"[CharacterImportConfigurator] Animations folder not found at {AnimationsFolder}");
                return;
            }

            var fbxFiles = Directory.GetFiles(AnimationsFolder, "*.fbx", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p)
                .ToArray();

            int configuredCount = 0;
            foreach (var absPath in fbxFiles)
            {
                string assetPath = absPath.Replace("\\", "/");
                int idx = assetPath.IndexOf("Assets/", StringComparison.Ordinal);
                if (idx >= 0) assetPath = assetPath.Substring(idx);

                string clipName = Path.GetFileNameWithoutExtension(assetPath);
                var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
                if (importer == null) continue;

                importer.animationType = ModelImporterAnimationType.Human;
                importer.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
                importer.sourceAvatar = playerAvatar;
                importer.importAnimation = true;
                importer.materialImportMode = ModelImporterMaterialImportMode.None;
                importer.animationCompression = ModelImporterAnimationCompression.KeyframeReduction;

                var clips = importer.defaultClipAnimations;
                if (clips != null && clips.Length > 0)
                {
                    bool shouldLoop = LoopingClips.Contains(clipName);
                    bool isJumpTakeoff = JumpTakeoffClips.Contains(clipName);

                    for (int i = 0; i < clips.Length; i++)
                    {
                        clips[i].name = clipName;
                        clips[i].loopTime = shouldLoop;
                        clips[i].loopPose = shouldLoop;
                        clips[i].lockRootRotation = true;
                        clips[i].keepOriginalOrientation = true;

                        // Jump takeoffs let CharacterController own vertical arc cleanly (no double-height bake).
                        // Grounded clips keep feet locked to floor height.
                        clips[i].lockRootHeightY = !isJumpTakeoff;
                        clips[i].keepOriginalPositionY = true;
                        clips[i].heightFromFeet = true;

                        // Trim running approach (f=0..11) and run-out tail (f=43..61) on Jump_Run_4 so it
                        // launches immediately on takeoff as a crisp 1.00s running jump (matching Jump_Run).
                        if (string.Equals(clipName, "Jump_Run_4", StringComparison.OrdinalIgnoreCase) && clips[i].lastFrame >= 42f)
                        {
                            clips[i].firstFrame = 12f;
                            clips[i].lastFrame = 42f;
                        }
                        else if (string.Equals(clipName, "Vault_Over", StringComparison.OrdinalIgnoreCase) && clips[i].lastFrame >= 32f)
                        {
                            clips[i].firstFrame = 3f;
                            clips[i].lastFrame = 32f;
                        }
                        else if (string.Equals(clipName, "Climb_Up", StringComparison.OrdinalIgnoreCase) && clips[i].lastFrame >= 96f)
                        {
                            // Trim initial hanging pause (f=0..29) and tail settle (f=97..115) for a crisp mantle
                            clips[i].firstFrame = 30f;
                            clips[i].lastFrame = 96f;
                        }

                        // IMPORTANT: applyRootMotion is false on Animator, so lockRootPositionXZ MUST be false!
                        // That strips baked XZ displacement out of the visual Hips pose so non-In-Place Mixamo clips
                        // (like Running Jump / Fall A Land To Run Forward) never fly ahead of the capsule and snap back.
                        clips[i].lockRootPositionXZ = false;
                        clips[i].keepOriginalPositionXZ = true;

                        // Anchor traversal clips (Climb_Up & Vault_Over) firmly to Feet so PlayerTraversalController
                        // owns exact collision-free placement outside walls without hovering or sinking.
                        if (string.Equals(clipName, "Climb_Up", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(clipName, "Vault_Over", StringComparison.OrdinalIgnoreCase))
                        {
                            clips[i].lockRootHeightY = false;
                            clips[i].keepOriginalPositionY = false;
                            clips[i].heightFromFeet = true;
                            clips[i].lockRootPositionXZ = false;
                            clips[i].keepOriginalPositionXZ = false;
                        }
                    }
                    importer.clipAnimations = clips;
                }

                importer.SaveAndReimport();
                configuredCount++;
            }

            Debug.Log($"[CharacterImportConfigurator] Configured {configuredCount} animation FBXs sharing avatar '{playerAvatar.name}'.");
        }

        public static string ValidateHumanoidBones()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (prefab == null) return "Character model not found.";

            var temp = PrefabUtility.InstantiatePrefab(prefab) as GameObject;
            if (temp == null) return "Failed to instantiate character model for validation.";

            try
            {
                var anim = temp.GetComponent<Animator>();
                if (anim == null || !anim.isHuman)
                    return "Animator missing or not Humanoid.";

                HumanBodyBones[] requiredBones =
                {
                    HumanBodyBones.Hips,
                    HumanBodyBones.Spine,
                    HumanBodyBones.Chest,
                    HumanBodyBones.UpperChest,
                    HumanBodyBones.Neck,
                    HumanBodyBones.Head,
                    HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
                    HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
                    HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
                    HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
                    HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
                    HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
                    HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
                    HumanBodyBones.LeftToes, HumanBodyBones.RightToes
                };

                var missing = new List<string>();
                foreach (var bone in requiredBones)
                {
                    if (anim.GetBoneTransform(bone) == null)
                        missing.Add(bone.ToString());
                }

                int fingerCount = 0;
                for (int b = (int)HumanBodyBones.LeftThumbProximal; b <= (int)HumanBodyBones.RightLittleDistal; b++)
                {
                    if (anim.GetBoneTransform((HumanBodyBones)b) != null)
                        fingerCount++;
                }

                string report = $"[BoneValidation] Valid={anim.avatar.isValid} Human={anim.isHuman} MissingCore=[{string.Join(", ", missing)}] FingerBones={fingerCount}/30";
                if (missing.Count > 0)
                    Debug.LogWarning(report);
                else
                    Debug.Log(report);
                return report;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(temp);
            }
        }

        private static Texture GetFirstTexture(Material mat, params string[] props)
        {
            foreach (var p in props)
            {
                if (mat.HasProperty(p))
                {
                    var t = mat.GetTexture(p);
                    if (t != null) return t;
                }
            }
            return null;
        }

        public static void EnsureFolder(string folderPath)
        {
            if (AssetDatabase.IsValidFolder(folderPath)) return;
            string[] parts = folderPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }
    }
}
