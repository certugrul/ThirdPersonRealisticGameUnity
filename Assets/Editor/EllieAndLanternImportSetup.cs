#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.EditorTools
{
    public static class EllieAndLanternImportSetup
    {
        private const string EllieRoot = "Assets/Characters/Ellie";
        private const string EllieFbxPath = EllieRoot + "/Model/Ellie_Character.fbx";
        private const string EllieTexDir = EllieRoot + "/Textures";
        private const string EllieMatDir = EllieRoot + "/Materials";
        private const string ElliePrefabPath = EllieRoot + "/Prefabs/Ellie_Character.prefab";
        private const string PlayerAnimatorPath = "Assets/Characters/Player/Animations/PlayerAnimator.controller";

        private const string LanternRoot = "Assets/Props/VintageLantern";
        private const string LanternFbxPath = LanternRoot + "/Model/VintageLantern_Handheld.fbx";
        private const string LanternMatDir = LanternRoot + "/Materials";
        private const string LanternPrefabPath = LanternRoot + "/Prefabs/VintageLantern_Handheld.prefab";

        [MenuItem("Tools/Lost Temple/Setup Ellie & Lantern (HDRP)")]
        public static void SetupAll()
        {
            SetupAllSilent();
            EditorUtility.DisplayDialog(
                "Lost Temple Setup Complete",
                "Ellie_Character.prefab (Humanoid + Baked Cargo PBR) and VintageLantern_Handheld.prefab (HDRP) are ready!\n\n" +
                "Prefabs:\n- " + ElliePrefabPath + "\n- " + LanternPrefabPath,
                "OK"
            );
        }

        public static void SetupAllSilent()
        {
            EnsureFolder(EllieMatDir);
            EnsureFolder(EllieRoot + "/Prefabs");
            EnsureFolder(LanternMatDir);
            EnsureFolder(LanternRoot + "/Prefabs");

            ConfigureTextures(EllieTexDir);
            AssetDatabase.Refresh();

            var ellieMaterials = CreateEllieMaterials();
            SetupEllieFbx(ellieMaterials);
            CreateElliePrefab(ellieMaterials);

            var lanternMaterials = CreateLanternMaterials();
            SetupLanternFbx(lanternMaterials);
            CreateLanternPrefab();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log("[EllieAndLanternImportSetup] Completed HDRP setup for Ellie_Character (Baked Cargo PBR) and VintageLantern_Handheld.");
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
                return;

            string[] parts = assetPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }

        private static Shader FindHdrpLitShader()
        {
            Shader s = Shader.Find("HDRP/Lit");
            if (s == null)
                s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null)
                s = Shader.Find("Standard");
            return s;
        }

        private static void ConfigureTextures(string folder)
        {
            string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                string lower = Path.GetFileName(path).ToLowerInvariant();
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null)
                    continue;

                bool changed = false;
                if (lower == "brown_eye.png")
                {
                    if (importer.alphaSource != TextureImporterAlphaSource.FromInput || !importer.alphaIsTransparency)
                    {
                        importer.alphaSource = TextureImporterAlphaSource.FromInput;
                        importer.alphaIsTransparency = true;
                        changed = true;
                    }
                }
                else if (lower.Contains("-norm") || lower.Contains("_norm") || lower.Contains("_normal"))
                {
                    if (importer.textureType != TextureImporterType.NormalMap || importer.sRGBTexture)
                    {
                        importer.textureType = TextureImporterType.NormalMap;
                        importer.sRGBTexture = false;
                        changed = true;
                    }
                }
                else if (lower.Contains("_hdrp_maskmap") || lower.Contains("_roughness") || lower.Contains("_ao") || lower.Contains("_metallic"))
                {
                    if (importer.sRGBTexture)
                    {
                        importer.sRGBTexture = false;
                        changed = true;
                    }
                }

                if (changed)
                    importer.SaveAndReimport();
            }
        }

        private static Texture2D LoadTex(string fileName)
        {
            return AssetDatabase.LoadAssetAtPath<Texture2D>(EllieTexDir + "/" + fileName);
        }

        private static Material CreateOrLoadMat(string path, Shader shader)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }
            return mat;
        }

        private static void SetHdrpSurfaceType(Material mat, bool transparent, bool alphaClip, bool doubleSided, float alphaCutoff = 0.35f)
        {
            if (mat.HasProperty("_SurfaceType"))
                mat.SetFloat("_SurfaceType", transparent ? 1f : 0f);
            if (mat.HasProperty("_AlphaCutoffEnable"))
                mat.SetFloat("_AlphaCutoffEnable", alphaClip ? 1f : 0f);
            if (mat.HasProperty("_AlphaCutoff"))
                mat.SetFloat("_AlphaCutoff", alphaCutoff);
            if (mat.HasProperty("_DoubleSidedEnable"))
                mat.SetFloat("_DoubleSidedEnable", doubleSided ? 1f : 0f);
            if (mat.HasProperty("_CullMode"))
                mat.SetFloat("_CullMode", doubleSided ? 0f : 2f);
            if (mat.HasProperty("_CullModeForward"))
                mat.SetFloat("_CullModeForward", doubleSided ? 0f : 2f);

            if (alphaClip)
            {
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else if (transparent)
            {
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.EnableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
                if (mat.HasProperty("_ZWrite"))
                    mat.SetFloat("_ZWrite", 0f);
                if (mat.HasProperty("_SrcBlend"))
                    mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend"))
                    mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                if (mat.HasProperty("_TransparentSortPriority"))
                    mat.SetFloat("_TransparentSortPriority", 0f);
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else
            {
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                if (mat.HasProperty("_ZWrite"))
                    mat.SetFloat("_ZWrite", 1f);
                mat.renderQueue = (int)RenderQueue.Geometry;
            }

            if (doubleSided)
                mat.EnableKeyword("_DOUBLESIDED_ON");
            else
                mat.DisableKeyword("_DOUBLESIDED_ON");
        }

        private static void AssignBaseColor(Material mat, Color color, Texture2D tex = null)
        {
            if (mat.HasProperty("_BaseColor"))
                mat.SetColor("_BaseColor", color);
            else if (mat.HasProperty("_Color"))
                mat.SetColor("_Color", color);

            if (tex != null)
            {
                if (mat.HasProperty("_BaseColorMap"))
                    mat.SetTexture("_BaseColorMap", tex);
                else if (mat.HasProperty("_MainTex"))
                    mat.SetTexture("_MainTex", tex);
            }
        }

        private static void AssignNormal(Material mat, Texture2D normalTex, float scale = 1f)
        {
            if (normalTex == null)
                return;
            if (mat.HasProperty("_NormalMap"))
            {
                mat.SetTexture("_NormalMap", normalTex);
                mat.EnableKeyword("_NORMALMAP");
            }
            else if (mat.HasProperty("_BumpMap"))
            {
                mat.SetTexture("_BumpMap", normalTex);
                mat.EnableKeyword("_NORMALMAP");
            }
            if (mat.HasProperty("_NormalScale"))
                mat.SetFloat("_NormalScale", scale);
        }

        private static void AssignMaskMap(Material mat, Texture2D maskTex)
        {
            if (maskTex == null)
                return;
            if (mat.HasProperty("_MaskMap"))
            {
                mat.SetTexture("_MaskMap", maskTex);
                mat.EnableKeyword("_MASKMAP");
            }
            if (mat.HasProperty("_SmoothnessRemapMin"))
                mat.SetFloat("_SmoothnessRemapMin", 0f);
            if (mat.HasProperty("_SmoothnessRemapMax"))
                mat.SetFloat("_SmoothnessRemapMax", 1f);
            if (mat.HasProperty("_MetallicRemapMin"))
                mat.SetFloat("_MetallicRemapMin", 0f);
            if (mat.HasProperty("_MetallicRemapMax"))
                mat.SetFloat("_MetallicRemapMax", 1f);
            if (mat.HasProperty("_AORemapMin"))
                mat.SetFloat("_AORemapMin", 0f);
            if (mat.HasProperty("_AORemapMax"))
                mat.SetFloat("_AORemapMax", 1f);
        }

        private static void AssignPbrValues(Material mat, float metallic, float smoothness)
        {
            if (mat.HasProperty("_Metallic"))
                mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness"))
                mat.SetFloat("_Smoothness", smoothness);
            else if (mat.HasProperty("_Glossiness"))
                mat.SetFloat("_Glossiness", smoothness);
        }

        private static Dictionary<string, Material> CreateEllieMaterials()
        {
            Shader shader = FindHdrpLitShader();
            var mats = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

            // 1. Freckled Skin (matte natural HDRP skin so forest sun doesn't wash out her face)
            var skin = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Skin.mat", shader);
            SetHdrpSurfaceType(skin, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(skin, new Color(0.92f, 0.88f, 0.84f, 1f), LoadTex("young_lightskinned_female_diffuse_freckles.png"));
            AssignPbrValues(skin, metallic: 0.0f, smoothness: 0.34f);
            HDMaterial.ValidateMaterial(skin);
            EditorUtility.SetDirty(skin);
            mats["skin"] = skin;

            // 2. Hazel-green glossy Eyes (alpha-clipped to hide transparent outer cornea disc at UV 0.90, 0.10)
            var eyes = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Eyes.mat", shader);
            SetHdrpSurfaceType(eyes, transparent: false, alphaClip: true, doubleSided: false, alphaCutoff: 0.5f);
            AssignBaseColor(eyes, new Color(0.92f, 0.98f, 0.88f, 1f), LoadTex("brown_eye.png"));
            AssignPbrValues(eyes, metallic: 0.0f, smoothness: 0.92f);
            HDMaterial.ValidateMaterial(eyes);
            EditorUtility.SetDirty(eyes);
            mats["eyes"] = eyes;

            // 3. Hair (matte chestnut sculpted strands with generated normal map)
            var hair = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Hair.mat", shader);
            SetHdrpSurfaceType(hair, transparent: false, alphaClip: false, doubleSided: true);
            AssignBaseColor(hair, new Color(0.38f, 0.28f, 0.22f, 1f), LoadTex("braid01_diffuse_brightginger.png"));
            AssignNormal(hair, LoadTex("braid01_strand_norm.png"), 0.85f);
            AssignPbrValues(hair, metallic: 0.0f, smoothness: 0.16f);
            HDMaterial.ValidateMaterial(hair);
            EditorUtility.SetDirty(hair);
            mats["hair"] = hair;

            // 4. Eyebrows
            var brows = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Eyebrows.mat", shader);
            SetHdrpSurfaceType(brows, transparent: false, alphaClip: false, doubleSided: true);
            AssignBaseColor(brows, new Color(0.26f, 0.19f, 0.14f, 1f), null);
            AssignPbrValues(brows, metallic: 0.0f, smoothness: 0.18f);
            HDMaterial.ValidateMaterial(brows);
            EditorUtility.SetDirty(brows);
            mats["eyebrows"] = brows;

            // 5. Eyelashes
            var lashes = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Eyelashes.mat", shader);
            SetHdrpSurfaceType(lashes, transparent: false, alphaClip: false, doubleSided: true);
            AssignBaseColor(lashes, new Color(0.08f, 0.07f, 0.06f, 1f), null);
            AssignPbrValues(lashes, metallic: 0.0f, smoothness: 0.22f);
            HDMaterial.ValidateMaterial(lashes);
            EditorUtility.SetDirty(lashes);
            mats["eyelashes"] = lashes;

            // 6. Hooded Cargo Jacket (Baked 2K PBR)
            var jacket = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_CargoJacket.mat", shader);
            SetHdrpSurfaceType(jacket, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(jacket, Color.white, LoadTex("CargoJacket_BaseColor.png"));
            AssignNormal(jacket, LoadTex("CargoJacket_Normal.png"), 1.0f);
            AssignMaskMap(jacket, LoadTex("CargoJacket_HDRP_MaskMap.png"));
            AssignPbrValues(jacket, metallic: 0.0f, smoothness: 0.16f);
            HDMaterial.ValidateMaterial(jacket);
            EditorUtility.SetDirty(jacket);
            mats["jacket"] = jacket;

            // 7. Ripstop Cargo Pants (Baked 2K PBR)
            var pants = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_CargoPants.mat", shader);
            SetHdrpSurfaceType(pants, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(pants, Color.white, LoadTex("CargoPants_BaseColor.png"));
            AssignNormal(pants, LoadTex("CargoPants_Normal.png"), 1.0f);
            AssignMaskMap(pants, LoadTex("CargoPants_HDRP_MaskMap.png"));
            AssignPbrValues(pants, metallic: 0.0f, smoothness: 0.18f);
            HDMaterial.ValidateMaterial(pants);
            EditorUtility.SetDirty(pants);
            mats["pants"] = pants;

            // 8. 3D Cargo Pockets & Flaps (Baked 1K PBR)
            var pockets = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_CargoPockets.mat", shader);
            SetHdrpSurfaceType(pockets, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(pockets, Color.white, LoadTex("CargoPockets_BaseColor.png"));
            AssignNormal(pockets, LoadTex("CargoPockets_Normal.png"), 1.0f);
            AssignMaskMap(pockets, LoadTex("CargoPockets_HDRP_MaskMap.png"));
            AssignPbrValues(pockets, metallic: 0.0f, smoothness: 0.18f);
            HDMaterial.ValidateMaterial(pockets);
            EditorUtility.SetDirty(pockets);
            mats["pockets"] = pockets;

            // 9. Reinforced Knee Panels (Baked 1K Cordura PBR)
            var knees = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_CargoKnees.mat", shader);
            SetHdrpSurfaceType(knees, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(knees, Color.white, LoadTex("CargoKnees_BaseColor.png"));
            AssignNormal(knees, LoadTex("CargoKnees_Normal.png"), 1.0f);
            AssignMaskMap(knees, LoadTex("CargoKnees_HDRP_MaskMap.png"));
            AssignPbrValues(knees, metallic: 0.0f, smoothness: 0.24f);
            HDMaterial.ValidateMaterial(knees);
            EditorUtility.SetDirty(knees);
            mats["knees"] = knees;

            // 10. Matte Gunmetal Snaps / Hardware
            var snaps = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_CargoSnaps.mat", shader);
            SetHdrpSurfaceType(snaps, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(snaps, new Color(0.18f, 0.19f, 0.20f, 1f));
            AssignPbrValues(snaps, metallic: 0.90f, smoothness: 0.65f);
            HDMaterial.ValidateMaterial(snaps);
            EditorUtility.SetDirty(snaps);
            mats["snaps"] = snaps;

            // 11. Dark Leather Ankle Boots (Baked 1K PBR)
            var boots = CreateOrLoadMat(EllieMatDir + "/Mat_Ellie_Boots.mat", shader);
            SetHdrpSurfaceType(boots, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(boots, Color.white, LoadTex("CargoBoots_BaseColor.png"));
            AssignNormal(boots, LoadTex("CargoBoots_Normal.png"), 1.0f);
            AssignMaskMap(boots, LoadTex("CargoBoots_HDRP_MaskMap.png"));
            AssignPbrValues(boots, metallic: 0.05f, smoothness: 0.48f);
            HDMaterial.ValidateMaterial(boots);
            EditorUtility.SetDirty(boots);
            mats["boots"] = boots;

            return mats;
        }

        private static void SetupEllieFbx(Dictionary<string, Material> mats)
        {
            var importer = AssetImporter.GetAtPath(EllieFbxPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogError("[EllieAndLanternImportSetup] Ellie FBX not found at " + EllieFbxPath);
                return;
            }

            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.isReadable = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
            importer.SaveAndReimport();

            var allAssets = AssetDatabase.LoadAllAssetsAtPath(EllieFbxPath);
            foreach (var obj in allAssets)
            {
                if (obj is Material srcMat)
                {
                    Material target = MatchEllieMaterial(srcMat.name, mats);
                    if (target != null)
                        importer.AddRemap(new AssetImporter.SourceAssetIdentifier(srcMat), target);
                }
            }
            importer.SaveAndReimport();
        }

        private static Material MatchEllieMaterial(string name, Dictionary<string, Material> mats)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("high-poly") || (n.Contains("eye") && !n.Contains("brow") && !n.Contains("lash"))) return mats["eyes"];
            if (n.Contains("brow")) return mats["eyebrows"];
            if (n.Contains("lash")) return mats["eyelashes"];
            if (n.Contains("braid") || n.Contains("hair") || n.Contains("ponytail")) return mats["hair"];
            if (n.Contains("jacket") || n.Contains("hood") || n.Contains("sweater") || n.Contains("shirt") || n.Contains("top") || n.Contains("turtleneck") || n.Contains("halter")) return mats["jacket"];
            if (n.Contains("pocket") || n.Contains("flap")) return mats["pockets"];
            if (n.Contains("knee") || n.Contains("cordura")) return mats["knees"];
            if (n.Contains("snap") || n.Contains("hardware") || n.Contains("buckle")) return mats["snaps"];
            if (n.Contains("cargo") || n.Contains("jean") || n.Contains("pant")) return mats["pants"];
            if (n.Contains("boot") || n.Contains("shoe")) return mats["boots"];
            if (n.Contains("skin") || n.Contains("body")) return mats["skin"];
            return null;
        }

        private static void CreateElliePrefab(Dictionary<string, Material> mats)
        {
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(EllieFbxPath);
            if (fbx == null)
                return;

            var instance = PrefabUtility.InstantiatePrefab(fbx) as GameObject;
            if (instance == null)
                return;

            instance.name = "Ellie_Character";

            var animator = instance.GetComponent<Animator>();
            if (animator == null)
                animator = instance.AddComponent<Animator>();

            var controller = AssetDatabase.LoadAssetAtPath<RuntimeAnimatorController>(PlayerAnimatorPath);
            if (controller != null)
                animator.runtimeAnimatorController = controller;

            foreach (var r in instance.GetComponentsInChildren<Renderer>(true))
            {
                string rn = r.gameObject.name.ToLowerInvariant();
                Material matched = null;
                if (rn.Contains("high-poly") || (rn.Contains("eye") && !rn.Contains("brow") && !rn.Contains("lash"))) matched = mats["eyes"];
                else if (rn.Contains("brow")) matched = mats["eyebrows"];
                else if (rn.Contains("lash")) matched = mats["eyelashes"];
                else if (rn.Contains("braid") || rn.Contains("hair")) matched = mats["hair"];
                else if (rn.Contains("pocket") || rn.Contains("flap")) matched = mats["pockets"];
                else if (rn.Contains("knee")) matched = mats["knees"];
                else if (rn.Contains("snap")) matched = mats["snaps"];
                else if (rn.Contains("jacket") || rn.Contains("hood") || rn.Contains("sweater") || rn.Contains("shirt") || rn.Contains("turtleneck") || rn.Contains("halter") || rn.Contains("top")) matched = mats["jacket"];
                else if (rn.Contains("jean") || rn.Contains("pant") || rn.Contains("cargo")) matched = mats["pants"];
                else if (rn.Contains("boot") || rn.Contains("shoe")) matched = mats["boots"];
                else if (rn == "human_body") matched = mats["skin"];

                if (matched != null)
                {
                    var arr = r.sharedMaterials;
                    for (int i = 0; i < arr.Length; i++)
                        arr[i] = matched;
                    r.sharedMaterials = arr;
                }
            }

            PrefabUtility.SaveAsPrefabAsset(instance, ElliePrefabPath);
            UnityEngine.Object.DestroyImmediate(instance);
        }

        private static Dictionary<string, Material> CreateLanternMaterials()
        {
            Shader shader = FindHdrpLitShader();
            var mats = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

            var steel = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_WeatheredSteel.mat", shader);
            SetHdrpSurfaceType(steel, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(steel, new Color(0.11f, 0.14f, 0.12f, 1f));
            AssignPbrValues(steel, metallic: 0.45f, smoothness: 0.56f);
            HDMaterial.ValidateMaterial(steel);
            EditorUtility.SetDirty(steel);
            mats["steel"] = steel;

            var brass = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_AgedBrass.mat", shader);
            SetHdrpSurfaceType(brass, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(brass, new Color(0.78f, 0.58f, 0.24f, 1f));
            AssignPbrValues(brass, metallic: 1.0f, smoothness: 0.72f);
            HDMaterial.ValidateMaterial(brass);
            EditorUtility.SetDirty(brass);
            mats["brass"] = brass;

            var wire = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_DarkIronWire.mat", shader);
            SetHdrpSurfaceType(wire, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(wire, new Color(0.08f, 0.08f, 0.09f, 1f));
            AssignPbrValues(wire, metallic: 0.88f, smoothness: 0.48f);
            HDMaterial.ValidateMaterial(wire);
            EditorUtility.SetDirty(wire);
            mats["wire"] = wire;

            var glass = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_Glass.mat", shader);
            SetHdrpSurfaceType(glass, transparent: true, alphaClip: false, doubleSided: false);
            AssignBaseColor(glass, new Color(0.95f, 0.92f, 0.85f, 0.22f));
            AssignPbrValues(glass, metallic: 0.0f, smoothness: 0.95f);
            HDMaterial.ValidateMaterial(glass);
            EditorUtility.SetDirty(glass);
            mats["glass"] = glass;

            var wick = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_Wick.mat", shader);
            SetHdrpSurfaceType(wick, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(wick, new Color(0.05f, 0.04f, 0.03f, 1f));
            AssignPbrValues(wick, metallic: 0.0f, smoothness: 0.08f);
            HDMaterial.ValidateMaterial(wick);
            EditorUtility.SetDirty(wick);
            mats["wick"] = wick;

            var flame = CreateOrLoadMat(LanternMatDir + "/Mat_Lantern_Flame.mat", shader);
            SetHdrpSurfaceType(flame, transparent: false, alphaClip: false, doubleSided: false);
            AssignBaseColor(flame, new Color(1.0f, 0.68f, 0.24f, 1f));
            AssignPbrValues(flame, metallic: 0.0f, smoothness: 0.1f);
            Color hdrFlame = new Color(1.0f, 0.56f, 0.16f, 1f) * 28f;
            if (flame.HasProperty("_UseEmissiveIntensity"))
                flame.SetFloat("_UseEmissiveIntensity", 0f);
            if (flame.HasProperty("_EmissiveColor"))
            {
                flame.SetColor("_EmissiveColor", hdrFlame);
                flame.SetColor("_EmissiveColorLDR", new Color(1.0f, 0.62f, 0.20f, 1f));
                flame.DisableKeyword("_EMISSIVE_COLOR_MAP");
            }
            if (flame.HasProperty("_EmissionColor"))
            {
                flame.SetColor("_EmissionColor", hdrFlame);
                flame.EnableKeyword("_EMISSION");
            }
            HDMaterial.ValidateMaterial(flame);
            EditorUtility.SetDirty(flame);
            mats["flame"] = flame;

            return mats;
        }

        private static void SetupLanternFbx(Dictionary<string, Material> mats)
        {
            var importer = AssetImporter.GetAtPath(LanternFbxPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogError("[EllieAndLanternImportSetup] Lantern FBX not found at " + LanternFbxPath);
                return;
            }

            importer.animationType = ModelImporterAnimationType.None;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
            importer.SaveAndReimport();

            var allAssets = AssetDatabase.LoadAllAssetsAtPath(LanternFbxPath);
            foreach (var obj in allAssets)
            {
                if (obj is Material srcMat)
                {
                    string n = srcMat.name.ToLowerInvariant();
                    Material target = null;
                    if (n.Contains("steel")) target = mats["steel"];
                    else if (n.Contains("brass")) target = mats["brass"];
                    else if (n.Contains("wire") || n.Contains("iron")) target = mats["wire"];
                    else if (n.Contains("glass")) target = mats["glass"];
                    else if (n.Contains("flame")) target = mats["flame"];
                    else if (n.Contains("wick")) target = mats["wick"];
                    if (target != null)
                        importer.AddRemap(new AssetImporter.SourceAssetIdentifier(srcMat), target);
                }
            }
            importer.SaveAndReimport();
        }

        private static void CreateLanternPrefab()
        {
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(LanternFbxPath);
            if (fbx == null)
                return;

            var instance = PrefabUtility.InstantiatePrefab(fbx) as GameObject;
            if (instance == null)
                return;

            instance.name = "VintageLantern_Handheld";

            // Directly assign validated HDRP/Lit lantern materials (Unity 6.4 ignores obsolete MaterialLocation.External)
            var lanternMats = CreateLanternMaterials();
            foreach (var r in instance.GetComponentsInChildren<Renderer>(true))
            {
                string n = r.name.ToLowerInvariant();
                Material target = lanternMats["steel"];
                if (n.Contains("brass") || n.Contains("burner") || n.Contains("filler") || n.Contains("adjuster") || n.Contains("thumbwheel"))
                    target = lanternMats["brass"];
                else if (n.Contains("wire") || n.Contains("guard") || n.Contains("handle") || n.Contains("finial"))
                    target = lanternMats["wire"];
                else if (n.Contains("glass"))
                    target = lanternMats["glass"];
                else if (n.Contains("flame"))
                    target = lanternMats["flame"];
                else if (n.Contains("wick"))
                    target = lanternMats["wick"];

                var arr = r.sharedMaterials;
                for (int i = 0; i < arr.Length; i++)
                    arr[i] = target;
                r.sharedMaterials = arr;
            }

            if (instance.GetComponent<Collider>() == null)
            {
                var col = instance.AddComponent<BoxCollider>();
                col.center = new Vector3(0f, 0.138f, 0f);
                col.size = new Vector3(0.15f, 0.28f, 0.15f);
            }

            Transform flamePoint = FindChildRecursive(instance.transform, "Lantern_FlamePoint");
            Transform lightParent = flamePoint != null ? flamePoint : instance.transform;
            var existingLight = lightParent.GetComponentInChildren<Light>();
            if (existingLight == null)
            {
                var lightGo = new GameObject("Lantern_PointLight");
                lightGo.transform.SetParent(lightParent, false);
                lightGo.transform.localPosition = flamePoint != null ? Vector3.zero : new Vector3(0f, 0.1066f, 0f);
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Point;
                light.lightUnit = LightUnit.Lumen;
                light.intensity = 520f;
                light.useColorTemperature = true;
                light.colorTemperature = 2350f;
                light.color = Color.white;
                light.range = 10.5f;
                light.shadows = LightShadows.Soft;

                var hd = lightGo.AddComponent<HDAdditionalLightData>();
                hd.EnableShadows(true);
                hd.SetShadowResolution(512);
                hd.affectsVolumetric = true;
                hd.volumetricDimmer = 1.6f;
                hd.slopeBias = 0.5f;
                hd.normalBias = 0.6f;
            }

            PrefabUtility.SaveAsPrefabAsset(instance, LanternPrefabPath);
            UnityEngine.Object.DestroyImmediate(instance);
        }

        private static Transform FindChildRecursive(Transform parent, string targetName)
        {
            foreach (Transform child in parent)
            {
                if (child.name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                    return child;
                Transform found = FindChildRecursive(child, targetName);
                if (found != null)
                    return found;
            }
            return null;
        }
    }
}
#endif
