using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LostTemple.Environment;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace LostTemple.Editor.EnvironmentSetup
{
    public static class ForestFacilitySceneBuilder
    {
        public const string ScenePath = "Assets/Scenes/ForestResearchFacility.unity";
        public const string PlayerPrefabPath = "Assets/Characters/Player/Prefabs/Player.prefab";
        public const string VolumeProfilePath = "Assets/Environment/ForestFacilityVolumeProfile.asset";
        public const string FoliageProfilePath = "Assets/Environment/FoliageDiffusionProfile.asset";
        public const string TerrainAssetPath = "Assets/Environment/Ground/ForestFacilityTerrain.asset";
        public const string LayerFolder = "Assets/Environment/Ground/Layers";

        private const string MatGroundDir = "Assets/Materials/Environment/Ground";
        private const string MatVegDir = "Assets/Materials/Environment/Vegetation";
        private const string MatArchDir = "Assets/Materials/Environment/Architecture";
        private const string MatDecalDir = "Assets/Materials/Environment/Decals";

        private const string PrefabBuildingDir = "Assets/Prefabs/Environment/Buildings";
        private const string PrefabVegDir = "Assets/Prefabs/Environment/Vegetation";
        private const string PrefabPropDir = "Assets/Prefabs/Environment/Props";

        private static readonly string[] GroundLayerNames =
        {
            "Ground_01_DampSoil",
            "Ground_02_WetMud",
            "Ground_03_DryEarth",
            "Ground_04_MossySoil",
            "Ground_05_FallenLeaves",
            "Ground_06_PebbledDirt",
            "Ground_07_RockSurface",
            "Ground_08_CrackedAsphalt",
            "Ground_09_OldConcrete",
            "Ground_10_WetConcrete",
            "Ground_11_MossyConcrete",
            "Ground_12_RootFloor",
        };

        private static readonly string[] DecalNames =
        {
            "Decal_ConcreteCrack",
            "Decal_RainStreak",
            "Decal_Grime",
            "Decal_RustDrip",
            "Decal_WallMoss",
            "Decal_SpalledConcrete",
            "Decal_AsphaltCrack",
            "Decal_TireTracks",
            "Decal_Footprints",
            "Decal_OilStain",
        };

        private static readonly string[] FoliageKeywords =
        {
            "twig", "leaf", "leaves", "needle", "fern", "grass", "shrub",
            "nettle", "weed", "foliage", "ivy", "frond", "bush", "clover", "branch",
        };

        private static readonly Vector2[] RoadWaypoints =
        {
            new Vector2(-46f, -46f),
            new Vector2(-34f, -34f),
            new Vector2(-23f, -24f),
            new Vector2(-12f, -13f),
            new Vector2(-9f, -9f),
            new Vector2(-2f, -1f),
            new Vector2(5f, 6f),
            new Vector2(11f, 11f),
        };

        private static readonly Vector2 FacilityCenter = new Vector2(17f, 20f);
        private static readonly Vector2 CheckpointCenter = new Vector2(-11.5f, -6.5f);
        private static readonly Vector2 CourtyardCenter = new Vector2(9f, 10f);

        private static readonly Dictionary<string, GameObject> PrefabCache = new Dictionary<string, GameObject>();
        private static readonly Dictionary<string, float> PrefabFootprintRadius = new Dictionary<string, float>();

        private static DiffusionProfileSettings _foliageProfile;
        private static Vector4 _foliageProfileGuidVec;
        private static float _foliageProfileHash;

        [MenuItem("LostTemple/Stage 2/Build Forgotten Research Facility")]
        public static void BuildAll()
        {
            EnsureFolders();
            PrefabCache.Clear();
            PrefabFootprintRadius.Clear();

            // AAA texture filtering & full mipmap quality
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            QualitySettings.globalTextureMipmapLimit = 0;

            ConfigureTextureImports();
            ConfigureModelImports();
            AssetDatabase.Refresh();

            _foliageProfile = CreateOrUpdateFoliageDiffusionProfile(out _foliageProfileGuidVec, out _foliageProfileHash);

            var sharedMats = BuildSharedMaterials();
            var decalMats = BuildDecalMaterials();
            var puddleMat = BuildPuddleMaterial();
            BuildAllPrefabs(sharedMats);
            AssetDatabase.SaveAssets();

            var terrainData = BuildTerrainData();
            BuildScene(terrainData, decalMats, puddleMat);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[ForestFacilitySceneBuilder] Forgotten Research Facility (AAA Photogrammetry Upgrade) built successfully.");
        }

        private static void EnsureFolders()
        {
            string[] dirs =
            {
                "Assets/Scenes",
                "Assets/Environment/Ground/Layers",
                MatGroundDir, MatVegDir, MatArchDir, MatDecalDir,
                PrefabBuildingDir, PrefabVegDir, PrefabPropDir
            };
            foreach (var d in dirs) EnsureFolder(d);
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string[] parts = path.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = cur + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(cur, parts[i]);
                cur = next;
            }
        }

        private static DiffusionProfileSettings CreateOrUpdateFoliageDiffusionProfile(out Vector4 guidVec, out float hashFloat)
        {
            var dp = AssetDatabase.LoadAssetAtPath<DiffusionProfileSettings>(FoliageProfilePath);
            if (dp == null)
            {
                dp = ScriptableObject.CreateInstance<DiffusionProfileSettings>();
                AssetDatabase.CreateAsset(dp, FoliageProfilePath);
            }

            dp.scatteringDistance = new Color(0.24f, 0.52f, 0.12f);
            dp.transmissionTint = new Color(0.50f, 0.72f, 0.18f);
            dp.indexOfRefraction = 1.38f;
            dp.worldScale = 0.25f;

            // Validate internal profile & read the EXACT uint hash generated by HDRP (prevents magenta missing-profile fallback!)
            var so = new SerializedObject(dp);
            var tmProp = so.FindProperty("profile.transmissionMode");
            if (tmProp != null) tmProp.intValue = 1; // ThinObject
            so.ApplyModifiedPropertiesWithoutUndo();

            uint realHash = 0u;
            var pfField = typeof(DiffusionProfileSettings).GetField("profile", BindingFlags.Instance | BindingFlags.NonPublic);
            object pfObj = pfField?.GetValue(dp);
            if (pfObj != null)
            {
                var valM = pfObj.GetType().GetMethod("Validate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                valM?.Invoke(pfObj, null);
                var hf = pfObj.GetType().GetField("hash", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (hf != null) realHash = (uint)hf.GetValue(pfObj);
            }
            if (realHash == 0u)
            {
                var hp = new SerializedObject(dp).FindProperty("profile.hash");
                if (hp != null) realHash = unchecked((uint)hp.longValue);
            }
            hashFloat = BitConverter.ToSingle(BitConverter.GetBytes(realHash), 0);

            var uc = typeof(DiffusionProfileSettings).GetMethod("UpdateCache", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            uc?.Invoke(dp, null);

            EditorUtility.SetDirty(dp);
            AssetDatabase.SaveAssets();

            // Register directly into HDRP DefaultVolumeProfile so runtime & edit mode ALWAYS resolve the profile hash!
            try
            {
                var defVol = GraphicsSettings.GetRenderPipelineSettings<HDRPDefaultVolumeProfileSettings>();
                if (defVol != null && defVol.volumeProfile != null)
                {
                    if (!defVol.volumeProfile.TryGet<DiffusionProfileList>(out var defList))
                        defList = defVol.volumeProfile.Add<DiffusionProfileList>(true);
                    var cur = defList.diffusionProfiles.value != null ? defList.diffusionProfiles.value.ToList() : new List<DiffusionProfileSettings>();
                    if (!cur.Contains(dp)) { cur.Add(dp); defList.diffusionProfiles.Override(cur.ToArray()); EditorUtility.SetDirty(defVol.volumeProfile); }
                }
            }
            catch (Exception ex) { Debug.LogWarning("[FoliageProfile] DefaultVolume register note: " + ex.Message); }

            string guid = AssetDatabase.AssetPathToGUID(FoliageProfilePath);
            guidVec = GuidToVector4(guid);
            Debug.Log($"[FoliageProfile] hash={realHash} asFloat={hashFloat} guid={guid}");
            return dp;
        }

        private static Vector4 GuidToVector4(string guid)
        {
            if (string.IsNullOrEmpty(guid) || guid.Length != 32) return Vector4.zero;
            byte[] bytes = new byte[16];
            for (int i = 0; i < 16; i++)
                bytes[i] = byte.Parse(guid.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber);
            return new Vector4(
                BitConverter.ToSingle(bytes, 0),
                BitConverter.ToSingle(bytes, 4),
                BitConverter.ToSingle(bytes, 8),
                BitConverter.ToSingle(bytes, 12));
        }

        private static void ConfigureTextureImports()
        {
            string[] texRoots = { "Assets/Textures/Environment", "Assets/Environment/Decals" };
            foreach (var root in texRoots)
            {
                if (!AssetDatabase.IsValidFolder(root)) continue;
                foreach (var g in AssetDatabase.FindAssets("t:Texture2D", new[] { root }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(g);
                    var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                    if (imp == null) continue;
                    bool dirty = false;
                    bool isNormal = path.EndsWith("_Normal.png", StringComparison.OrdinalIgnoreCase);
                    bool isMask = path.EndsWith("_MaskMap.png", StringComparison.OrdinalIgnoreCase);
                    bool isDecal = path.StartsWith("Assets/Environment/Decals/", StringComparison.OrdinalIgnoreCase);
                    bool isPuddle = path.EndsWith("WetPuddle_Albedo.png", StringComparison.OrdinalIgnoreCase);
                    bool isArch4k = path.Contains("Arch_BrutalistConcrete") || path.Contains("Arch_MossyConcrete") ||
                                    path.Contains("Arch_BoardConcrete") || path.Contains("Arch_DarkSteel") ||
                                    path.Contains("Arch_CorrugatedMetal") || path.Contains("Arch_VehiclePaint");
                    bool hasAlpha = isDecal || isPuddle || (path.Contains("/PolyHaven/") && path.EndsWith("_Albedo.png", StringComparison.OrdinalIgnoreCase));

                    var desiredType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                    if (imp.textureType != desiredType) { imp.textureType = desiredType; dirty = true; }
                    bool desiredSrgb = !isNormal && !isMask;
                    if (imp.sRGBTexture != desiredSrgb) { imp.sRGBTexture = desiredSrgb; dirty = true; }
                    if (!imp.mipmapEnabled) { imp.mipmapEnabled = true; dirty = true; }
                    if (imp.anisoLevel != 8) { imp.anisoLevel = 8; dirty = true; }
                    if (hasAlpha && imp.DoesSourceTextureHaveAlpha() && !imp.alphaIsTransparency)
                    {
                        imp.alphaIsTransparency = true;
                        dirty = true;
                    }
                    if ((isDecal || isPuddle) && imp.wrapMode != TextureWrapMode.Clamp)
                    {
                        imp.wrapMode = TextureWrapMode.Clamp;
                        dirty = true;
                    }
                    else if (!isDecal && !isPuddle && imp.wrapMode != TextureWrapMode.Repeat)
                    {
                        imp.wrapMode = TextureWrapMode.Repeat;
                        dirty = true;
                    }
                    int desiredMax = isArch4k ? 4096 : 2048;
                    if (imp.maxTextureSize < desiredMax) { imp.maxTextureSize = desiredMax; dirty = true; }
                    if (imp.textureCompression != TextureImporterCompression.CompressedHQ && !isNormal)
                    {
                        imp.textureCompression = TextureImporterCompression.Compressed;
                    }
                    if (dirty) imp.SaveAndReimport();
                }
            }
        }

        private static void ConfigureModelImports()
        {
            string[] roots =
            {
                "Assets/Environment/Buildings",
                "Assets/Environment/Trees",
                "Assets/Environment/Rocks",
                "Assets/Environment/Foliage",
                "Assets/Environment/IndustrialProps",
            };
            foreach (var root in roots)
            {
                if (!AssetDatabase.IsValidFolder(root)) continue;
                foreach (var g in AssetDatabase.FindAssets("t:Model", new[] { root }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(g);
                    var imp = AssetImporter.GetAtPath(path) as ModelImporter;
                    if (imp == null) continue;
                    bool dirty = false;
                    if (imp.importNormals != ModelImporterNormals.Import) { imp.importNormals = ModelImporterNormals.Import; dirty = true; }
                    if (imp.materialImportMode != ModelImporterMaterialImportMode.ImportStandard) { imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard; dirty = true; }
                    if (Mathf.Abs(imp.globalScale - 1f) > 0.001f) { imp.globalScale = 1f; dirty = true; }
                    if (imp.animationType != ModelImporterAnimationType.None) { imp.animationType = ModelImporterAnimationType.None; dirty = true; }
                    bool wantReadable = root.EndsWith("/Trees", StringComparison.OrdinalIgnoreCase);
                    if (imp.isReadable != wantReadable) { imp.isReadable = wantReadable; dirty = true; }
                    if (dirty) imp.SaveAndReimport();
                }
            }
        }

        private static Material CreateOrLoadHdrpLit(
            string matPath,
            Texture2D albedo,
            Texture2D normal,
            Texture2D mask,
            Color tint,
            float smoothness,
            float metallic,
            float normalScale = 1.15f,
            bool doubleSided = false,
            bool transparent = false,
            bool alphaClipFoliage = false,
            Vector2? tiling = null,
            float maxSmoothness = 0.38f)
        {
            var shader = Shader.Find("HDRP/Lit");
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, matPath);
            }
            mat.shader = shader;
            mat.enableInstancing = !transparent;

            mat.SetColor("_BaseColor", tint);
            mat.SetTexture("_BaseColorMap", albedo);

            if (normal != null)
            {
                mat.SetTexture("_NormalMap", normal);
                mat.SetFloat("_NormalScale", normalScale);
                mat.EnableKeyword("_NORMALMAP");
                mat.EnableKeyword("_NORMALMAP_TANGENT_SPACE");
            }
            else
            {
                mat.SetTexture("_NormalMap", null);
                mat.DisableKeyword("_NORMALMAP");
            }

            if (mask != null)
            {
                mat.SetTexture("_MaskMap", mask);
                mat.EnableKeyword("_MASKMAP");
                mat.SetFloat("_Metallic", 1.0f);
                mat.SetFloat("_Smoothness", 1.0f);
                mat.SetFloat("_SmoothnessRemapMin", 0.0f);
                mat.SetFloat("_SmoothnessRemapMax", maxSmoothness);
                mat.SetFloat("_AORemapMin", 0.0f);
                mat.SetFloat("_AORemapMax", 1.0f);
            }
            else
            {
                mat.SetTexture("_MaskMap", null);
                mat.DisableKeyword("_MASKMAP");
                mat.SetFloat("_Metallic", metallic);
                mat.SetFloat("_Smoothness", smoothness);
            }

            if (tiling.HasValue)
            {
                mat.SetTextureScale("_BaseColorMap", tiling.Value);
                mat.SetTextureScale("_NormalMap", tiling.Value);
                mat.SetTextureScale("_MaskMap", tiling.Value);
            }

            if (alphaClipFoliage)
            {
                mat.SetFloat("_SurfaceType", 0f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetFloat("_AlphaCutoffEnable", 1f);
                mat.SetFloat("_AlphaCutoff", 0.36f);
                mat.SetFloat("_AlphaCutoffShadow", 0.42f);
                mat.SetFloat("_AlphaCutoffPrepass", 0.36f);
                mat.SetFloat("_AlphaCutoffPostpass", 0.36f);
                mat.EnableKeyword("_ALPHATEST_ON");

                mat.SetFloat("_DoubleSidedEnable", 1f);
                mat.SetFloat("_DoubleSidedNormalMode", 1f);
                mat.SetFloat("_CullMode", 0f);
                mat.SetFloat("_CullModeForward", 0f);
                mat.EnableKeyword("_DOUBLESIDED_ON");

                // HDRP Translucent Foliage SSS (MaterialId.Translucent == 5)
                mat.SetFloat("_MaterialID", 5f);
                mat.SetFloat("_Thickness", 0.45f);
                mat.SetVector("_DiffusionProfileAsset", _foliageProfileGuidVec);
                mat.SetFloat("_DiffusionProfileHash", _foliageProfileHash);
                mat.EnableKeyword("_MATERIAL_FEATURE_TRANSMISSION");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
            }
            else if (transparent)
            {
                mat.SetFloat("_AlphaCutoffEnable", 0f);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_MaterialID", 1f);
                mat.DisableKeyword("_MATERIAL_FEATURE_TRANSMISSION");
                mat.SetFloat("_SurfaceType", 1f);
                mat.SetFloat("_BlendMode", 0f);
                mat.SetFloat("_ZWrite", 0f);
                mat.SetFloat("_EnableBlendModePreserveSpecularLighting", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ENABLE_FOG_ON_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
                if (doubleSided)
                {
                    mat.SetFloat("_DoubleSidedEnable", 1f);
                    mat.SetFloat("_DoubleSidedNormalMode", 1f);
                    mat.SetFloat("_CullMode", 0f);
                }
            }
            else
            {
                mat.SetFloat("_AlphaCutoffEnable", 0f);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.SetFloat("_MaterialID", 1f);
                mat.DisableKeyword("_MATERIAL_FEATURE_TRANSMISSION");
                mat.SetFloat("_SurfaceType", 0f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.SetFloat("_DoubleSidedEnable", doubleSided ? 1f : 0f);
                mat.SetFloat("_CullMode", doubleSided ? 0f : 2f);
                mat.renderQueue = (int)RenderQueue.Geometry;
            }

            HDMaterial.ValidateMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static Material CreateOrLoadHdrpLit(string matPath, string texBasePath, Color tint, float smoothness, float metallic, bool doubleSided = false, bool transparent = false, float normalScale = 1.2f, float maxSmoothness = 0.38f)
        {
            Texture2D albedo = !string.IsNullOrEmpty(texBasePath) ? AssetDatabase.LoadAssetAtPath<Texture2D>(texBasePath + "_Albedo.png") : null;
            Texture2D normal = !string.IsNullOrEmpty(texBasePath) ? AssetDatabase.LoadAssetAtPath<Texture2D>(texBasePath + "_Normal.png") : null;
            Texture2D mask = !string.IsNullOrEmpty(texBasePath) ? AssetDatabase.LoadAssetAtPath<Texture2D>(texBasePath + "_MaskMap.png") : null;
            return CreateOrLoadHdrpLit(matPath, albedo, normal, mask, tint, smoothness, metallic, normalScale, doubleSided, transparent, false, null, maxSmoothness);
        }

        private static Dictionary<string, Material> BuildSharedMaterials()
        {
            var dict = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
            string archTex = "Assets/Textures/Environment/Architecture/";
            string grdTex = "Assets/Textures/Environment/Ground/";

            dict["Mat_BrutalistConcrete"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_BrutalistConcrete.mat", archTex + "Arch_BrutalistConcrete", new Color(0.88f, 0.88f, 0.86f, 1f), 0.25f, 0f, false, false, 1.35f, 0.34f);
            dict["Mat_BoardConcrete"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_BoardConcrete.mat", archTex + "Arch_BoardConcrete", new Color(0.90f, 0.90f, 0.88f, 1f), 0.26f, 0f, false, false, 1.35f, 0.34f);
            dict["Mat_DarkSteel"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_DarkSteel.mat", archTex + "Arch_DarkSteel", new Color(0.74f, 0.77f, 0.80f, 1f), 0.38f, 0.72f, false, false, 1.25f, 0.52f);
            dict["Mat_MossyConcrete"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_MossyConcrete.mat", archTex + "Arch_MossyConcrete", new Color(0.76f, 0.77f, 0.74f, 1f), 0.20f, 0f, false, false, 1.40f, 0.30f);
            dict["Mat_WetConcrete"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_WetConcrete.mat", grdTex + "Ground_10_WetConcrete", Color.white, 0.50f, 0f, false, false, 1.25f, 0.50f);
            dict["Mat_RustedSteel"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_RustedSteel.mat", archTex + "Arch_RustedSteel", new Color(0.84f, 0.80f, 0.76f, 1f), 0.32f, 0.55f, false, false, 1.35f, 0.44f);
            dict["Mat_PeelingMetal"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_PeelingMetal.mat", archTex + "Arch_PeelingMetal", new Color(0.90f, 0.92f, 0.90f, 1f), 0.30f, 0.35f, false, false, 1.30f, 0.44f);
            dict["Mat_CorrugatedMetal"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_CorrugatedMetal.mat", archTex + "Arch_CorrugatedMetal", new Color(0.88f, 0.85f, 0.82f, 1f), 0.28f, 0.45f, false, false, 1.35f, 0.44f);
            dict["Mat_VehiclePaint"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_VehiclePaint.mat", archTex + "Arch_PeelingMetal", new Color(0.62f, 0.72f, 0.65f, 1f), 0.42f, 0.40f, false, false, 1.15f, 0.52f);
            dict["Mat_WeatheredWood"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_WeatheredWood.mat", archTex + "Arch_WeatheredWood", Color.white, 0.18f, 0f, false, false, 1.35f, 0.26f);

            dict["Mat_FacilitySign"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_FacilitySign.mat", archTex + "Sign_FacilityMain", Color.white, 0.20f, 0.06f, false, false, 0.8f, 0.30f);
            dict["Mat_CheckpointSign"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_CheckpointSign.mat", archTex + "Sign_Checkpoint", Color.white, 0.20f, 0.06f, false, false, 0.8f, 0.30f);
            dict["Mat_RoadSignFace"] = dict["Mat_CheckpointSign"];

            dict["Mat_DirtyBrokenGlass"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_DirtyBrokenGlass.mat", null, new Color(0.24f, 0.32f, 0.34f, 0.38f), 0.88f, 0.12f, true, true, 1.0f, 0.88f);
            dict["Mat_HeadlightGlass"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_HeadlightGlass.mat", null, new Color(0.82f, 0.84f, 0.76f, 0.72f), 0.90f, 0.10f, true, true, 1.0f, 0.90f);
            dict["Mat_TaillightRed"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_TaillightRed.mat", null, new Color(0.52f, 0.06f, 0.05f, 0.84f), 0.86f, 0.06f, true, true, 1.0f, 0.86f);
            dict["Mat_ChromeTrim"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_ChromeTrim.mat", null, new Color(0.58f, 0.60f, 0.62f, 1f), 0.68f, 0.85f, false, false, 1.0f, 0.68f);
            dict["Mat_RubberTire"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_RubberTire.mat", null, new Color(0.09f, 0.09f, 0.09f, 1f), 0.20f, 0f, false, false, 1.0f, 0.24f);
            dict["Mat_VehicleInterior"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_VehicleInterior.mat", null, new Color(0.11f, 0.11f, 0.11f, 1f), 0.16f, 0f, false, false, 1.0f, 0.20f);
            dict["Mat_Dashboard"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_Dashboard.mat", null, new Color(0.14f, 0.15f, 0.15f, 1f), 0.24f, 0f, false, false, 1.0f, 0.28f);
            dict["Mat_SignPaper"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_SignPaper.mat", null, new Color(0.76f, 0.72f, 0.62f, 1f), 0.10f, 0f, false, false, 1.0f, 0.14f);
            dict["Mat_OldBeige"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_OldBeige.mat", null, new Color(0.55f, 0.52f, 0.45f, 1f), 0.26f, 0f, false, false, 1.0f, 0.30f);
            dict["Mat_CrackedScreen"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_CrackedScreen.mat", null, new Color(0.06f, 0.10f, 0.10f, 1f), 0.82f, 0.10f, false, false, 1.0f, 0.82f);
            dict["Mat_WornFabric"] = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_WornFabric.mat", null, new Color(0.20f, 0.19f, 0.17f, 1f), 0.12f, 0f, false, false, 1.0f, 0.16f);

            var fluor = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_FluorescentEmissive.mat", null, new Color(0.88f, 0.94f, 0.88f, 1f), 0.55f, 0f, false, false, 1.0f, 0.55f);
            fluor.SetColor("_EmissiveColor", new Color(1.65f, 1.80f, 1.65f, 1f));
            fluor.SetFloat("_UseEmissiveIntensity", 0f);
            fluor.SetFloat("_EmissiveExposureWeight", 0.35f);
            fluor.EnableKeyword("_EMISSION");
            HDMaterial.ValidateMaterial(fluor);
            EditorUtility.SetDirty(fluor);
            dict["Mat_FluorescentEmissive"] = fluor;

            var led = CreateOrLoadHdrpLit($"{MatArchDir}/Mat_AccessLED.mat", null, new Color(0.95f, 0.20f, 0.10f, 1f), 0.65f, 0f, false, false, 1.0f, 0.65f);
            led.SetColor("_EmissiveColor", new Color(3.2f, 0.45f, 0.15f, 1f));
            led.SetFloat("_UseEmissiveIntensity", 0f);
            led.SetFloat("_EmissiveExposureWeight", 0.25f);
            led.DisableKeyword("_EMISSIVE_COLOR_MAP");
            led.EnableKeyword("_EMISSION");
            HDMaterial.ValidateMaterial(led);
            EditorUtility.SetDirty(led);
            dict["Mat_AccessLED"] = led;

            dict["Mat_IvyLeaf"] = CreateOrLoadHdrpLit($"{MatVegDir}/Mat_IvyLeaf.mat", null, new Color(0.12f, 0.24f, 0.09f, 1f), 0.24f, 0f, true, false, 1.0f, 0.30f);
            dict["Mat_IvyStem"] = CreateOrLoadHdrpLit($"{MatVegDir}/Mat_IvyStem.mat", null, new Color(0.17f, 0.13f, 0.09f, 1f), 0.16f, 0f, false, false, 1.0f, 0.24f);
            return dict;
        }

        private static Material BuildPuddleMaterial()
        {
            string matPath = $"{MatGroundDir}/Mat_RoadPuddle.mat";
            var puddleTex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/Environment/Ground/WetPuddle_Albedo.png");
            var nrm = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/Environment/Ground/Ground_02_WetMud_Normal.png");
            var mat = CreateOrLoadHdrpLit(matPath, puddleTex, nrm, null, new Color(0.58f, 0.68f, 0.74f, 0.46f), 0.98f, 0.04f, 0.10f, false, true, false, null, 0.98f);
            if (nrm != null) mat.SetTextureScale("_NormalMap", new Vector2(3.5f, 3.5f));
            HDMaterial.ValidateMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static List<Material> BuildDecalMaterials()
        {
            var list = new List<Material>();
            var sh = Shader.Find("HDRP/Decal");
            if (sh == null) return list;
            foreach (var name in DecalNames)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Environment/Decals/{name}.png");
                if (tex == null) continue;
                string matPath = $"{MatDecalDir}/{name}.mat";
                var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
                if (mat == null)
                {
                    mat = new Material(sh);
                    AssetDatabase.CreateAsset(mat, matPath);
                }
                mat.shader = sh;
                mat.SetTexture("_BaseColorMap", tex);
                mat.SetFloat("_AffectAlbedo", 1f);
                mat.SetFloat("_AffectNormal", 0f);
                mat.SetFloat("_AffectMetal", 0f);
                mat.SetFloat("_AffectSmoothness", 1f);
                mat.SetFloat("_AffectAO", 0f);
                mat.EnableKeyword("_MATERIAL_AFFECTS_ALBEDO");
                mat.EnableKeyword("_MATERIAL_AFFECTS_MASKMAP");
                mat.DisableKeyword("_MATERIAL_AFFECTS_NORMAL");
                EditorUtility.SetDirty(mat);
                list.Add(mat);
            }
            return list;
        }

        private class PhTexGroup
        {
            public string Prefix;
            public Texture2D Albedo;
            public Texture2D Normal;
            public Texture2D Mask;
            public bool HasAlpha;
        }

        private static List<PhTexGroup> LoadPolyHavenGroups(string assetName)
        {
            string dir = $"Assets/Textures/Environment/PolyHaven/{assetName}";
            var list = new List<PhTexGroup>();
            if (!AssetDatabase.IsValidFolder(dir)) return list;

            var byPrefix = new Dictionary<string, PhTexGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in AssetDatabase.FindAssets("t:Texture2D", new[] { dir }))
            {
                string path = AssetDatabase.GUIDToAssetPath(g);
                string fn = Path.GetFileNameWithoutExtension(path);
                string suffix = null;
                if (fn.EndsWith("_Albedo", StringComparison.OrdinalIgnoreCase)) suffix = "_Albedo";
                else if (fn.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase)) suffix = "_Normal";
                else if (fn.EndsWith("_MaskMap", StringComparison.OrdinalIgnoreCase)) suffix = "_MaskMap";
                if (suffix == null) continue;

                string pref = fn.Substring(0, fn.Length - suffix.Length);
                if (!byPrefix.TryGetValue(pref, out var grp))
                {
                    grp = new PhTexGroup { Prefix = pref };
                    byPrefix[pref] = grp;
                }
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (suffix == "_Albedo")
                {
                    grp.Albedo = tex;
                    var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                    grp.HasAlpha = imp != null && imp.DoesSourceTextureHaveAlpha();
                }
                else if (suffix == "_Normal") grp.Normal = tex;
                else if (suffix == "_MaskMap") grp.Mask = tex;
            }
            list.AddRange(byPrefix.Values.Where(x => x.Albedo != null).OrderBy(x => x.Prefix));
            return list;
        }

        private static string NormalizeMaterialToken(string raw)
        {
            return (raw ?? "")
                .ToLowerInvariant()
                .Trim()
                .Replace("branches", "branch")
                .Replace("twigs", "twig");
        }

        private static PhTexGroup MatchPolyHavenGroup(string slotName, List<PhTexGroup> groups)
        {
            if (groups.Count == 0) return null;
            if (groups.Count == 1) return groups[0];

            string s = (slotName ?? "").ToLowerInvariant().Trim();
            string sNorm = NormalizeMaterialToken(s);

            // 0. Pine mature trunk_* meshes carry tiling UVs intended for Blender's dual-shader blend;
            // map them to the seamless tiling pine_tree_01_bark PBR set instead of the non-tileable atlas.
            if (s.StartsWith("pine_tree_01_trunk_"))
            {
                var tileBark = groups.FirstOrDefault(g => g.Prefix.Equals("pine_tree_01_bark", StringComparison.OrdinalIgnoreCase));
                if (tileBark != null) return tileBark;
            }

            // 1. Exact match (or singular/plural normalized exact match)
            var exact = groups.FirstOrDefault(g =>
            {
                string p = g.Prefix.ToLowerInvariant().Trim();
                return s == p || sNorm == NormalizeMaterialToken(p);
            });
            if (exact != null) return exact;

            // 2. Most specific (longest) prefix containment match first
            var byLength = groups.OrderByDescending(g => g.Prefix.Length).ToList();
            var best = byLength.FirstOrDefault(g =>
            {
                string p = g.Prefix.ToLowerInvariant().Trim();
                string pNorm = NormalizeMaterialToken(p);
                return s.Contains(p) || p.Contains(s) || sNorm.Contains(pNorm) || pNorm.Contains(sNorm);
            });
            // Guard against matching a shorter generic bark prefix when slot clearly asks for leaves/twigs/dead branches
            bool isDeadWood = s.Contains("dead");
            bool slotIsLeafy = !isDeadWood && (s.Contains("leaf") || s.Contains("leaves") || s.Contains("twig") || s.Contains("needle") || s.Contains("frond"));
            if (best != null && (!slotIsLeafy || best.HasAlpha))
                return best;

            // 3. Semantic fallback: dead branches always map to opaque bark/trunk
            if (isDeadWood || s.Contains("bark") || s.Contains("trunk") || s.Contains("wood") || s.Contains("stem"))
            {
                var bark = byLength.FirstOrDefault(g => !g.HasAlpha && (g.Prefix.ToLowerInvariant().Contains("bark") || g.Prefix.ToLowerInvariant().Contains("trunk")))
                           ?? byLength.FirstOrDefault(g => !g.HasAlpha);
                if (bark != null) return bark;
            }
            if (slotIsLeafy || FoliageKeywords.Any(k => s.Contains(k)))
            {
                var fol = byLength.FirstOrDefault(g => g.HasAlpha)
                          ?? byLength.FirstOrDefault(g => FoliageKeywords.Any(k => g.Prefix.ToLowerInvariant().Contains(k)));
                if (fol != null) return fol;
            }
            foreach (var tok in new[] { "trunk_a", "trunk_b", "trunk_c", "twig", "leaves", "leaf", "bark" })
            {
                if (s.Contains(tok))
                {
                    var m = byLength.FirstOrDefault(g => g.Prefix.ToLowerInvariant().Contains(tok));
                    if (m != null) return m;
                }
            }
            return byLength.FirstOrDefault(g => !g.HasAlpha) ?? groups[0];
        }

        private static Material FindLegacyExtractedMaterial(string assetName, string categoryDir, string texSubDir, bool doubleSided)
        {
            string texBase = $"Assets/Textures/Environment/{texSubDir}/{assetName}";
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(texBase + "_Albedo.png") == null) return null;
            return CreateOrLoadHdrpLit($"{categoryDir}/Mat_{assetName}.mat", texBase, Color.white, 0.22f, 0f, doubleSided, false, 1.25f);
        }

        private static void BuildAllPrefabs(Dictionary<string, Material> sharedMats)
        {
            BuildCategoryPrefabs("Assets/Environment/Buildings", PrefabBuildingDir, MatArchDir, "Architecture", sharedMats, ColliderMode.MeshNonConvex, false, false);
            BuildCategoryPrefabs("Assets/Environment/Trees", PrefabVegDir, MatVegDir, "Vegetation", sharedMats, ColliderMode.TreeTrunk, true, true);
            BuildCategoryPrefabs("Assets/Environment/Rocks", PrefabPropDir, MatGroundDir, "Ground", sharedMats, ColliderMode.MeshConvex, false, false);
            BuildCategoryPrefabs("Assets/Environment/Foliage", PrefabVegDir, MatVegDir, "Vegetation", sharedMats, ColliderMode.None, true, true);
            BuildCategoryPrefabs("Assets/Environment/IndustrialProps", PrefabPropDir, MatArchDir, "Architecture", sharedMats, ColliderMode.Box, false, false);
        }

        private enum ColliderMode { None, Box, MeshConvex, MeshNonConvex, TreeTrunk }

        private static void BuildCategoryPrefabs(string fbxDir, string prefabDir, string matDir, string texSub, Dictionary<string, Material> sharedMats, ColliderMode colMode, bool vegCategory, bool windSway)
        {
            if (!AssetDatabase.IsValidFolder(fbxDir)) return;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { fbxDir }))
            {
                string fbxPath = AssetDatabase.GUIDToAssetPath(guid);
                string assetName = Path.GetFileNameWithoutExtension(fbxPath);
                var fbxAsset = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                if (fbxAsset == null) continue;

                var inst = (GameObject)PrefabUtility.InstantiatePrefab(fbxAsset);
                inst.name = assetName;
                PrefabUtility.UnpackPrefabInstance(inst, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

                var phGroups = LoadPolyHavenGroups(assetName);
                Material legacyMat = phGroups.Count == 0 ? FindLegacyExtractedMaterial(assetName, matDir, texSub, vegCategory) : null;

                var renderers = inst.GetComponentsInChildren<MeshRenderer>(true);
                foreach (var r in renderers)
                {
                    var cur = r.sharedMaterials;
                    var next = new Material[cur.Length];
                    for (int i = 0; i < cur.Length; i++)
                    {
                        string slotName = cur[i] != null ? cur[i].name.Replace(" (Instance)", "").Trim() : "";
                        if (phGroups.Count > 0 && slotName.ToLowerInvariant().Contains("glass"))
                        {
                            next[i] = sharedMats["Mat_DirtyBrokenGlass"];
                        }
                        else if (phGroups.Count > 0)
                        {
                            var grp = MatchPolyHavenGroup(slotName, phGroups);
                            string grpLo = grp.Prefix.ToLowerInvariant();
                            string slotLo = slotName.ToLowerInvariant();
                            bool isSolidBranch = grpLo.Contains("branch") && !grpLo.Contains("leaf") && !grpLo.Contains("leaves") && !grpLo.Contains("twig") && !grpLo.Contains("needle");
                            bool isFoliage = grp.HasAlpha && !isSolidBranch && (vegCategory || FoliageKeywords.Any(k => grpLo.Contains(k) || slotLo.Contains(k)));
                            bool isMetalProp = assetName.StartsWith("Prop_") && (assetName.Contains("Barrel") || assetName.Contains("Lamp") || assetName.Contains("Pipes") || assetName.Contains("Generator"));
                            bool isBarkWood = assetName.StartsWith("Tree_") || assetName.Contains("Crate") || assetName.Contains("DryBranches") || grp.Prefix.ToLowerInvariant().Contains("bark") || grp.Prefix.ToLowerInvariant().Contains("trunk");
                            float maxSm = isFoliage ? 0.30f : (isMetalProp ? 0.46f : (isBarkWood ? 0.26f : 0.38f));
                            string mPath = $"{matDir}/Mat_{assetName}_{grp.Prefix}.mat";
                            next[i] = CreateOrLoadHdrpLit(
                                mPath,
                                grp.Albedo,
                                grp.Normal,
                                grp.Mask,
                                Color.white,
                                0.24f,
                                0f,
                                isFoliage ? 1.15f : 1.30f,
                                isFoliage,
                                false,
                                isFoliage,
                                null,
                                maxSm);
                        }
                        else if (legacyMat != null)
                        {
                            next[i] = legacyMat;
                        }
                        else if (sharedMats.TryGetValue(slotName, out var mapped))
                        {
                            next[i] = mapped;
                        }
                        else
                        {
                            string lo = slotName.ToLowerInvariant();
                            if (lo.Contains("headlight")) next[i] = sharedMats["Mat_HeadlightGlass"];
                            else if (lo.Contains("taillight")) next[i] = sharedMats["Mat_TaillightRed"];
                            else if (lo.Contains("glass")) next[i] = sharedMats["Mat_DirtyBrokenGlass"];
                            else if (lo.Contains("boardconcrete")) next[i] = sharedMats["Mat_BoardConcrete"];
                            else if (lo.Contains("darksteel")) next[i] = sharedMats["Mat_DarkSteel"];
                            else if (lo.Contains("corrugated")) next[i] = sharedMats["Mat_CorrugatedMetal"];
                            else if (lo.Contains("vehiclepaint")) next[i] = sharedMats["Mat_VehiclePaint"];
                            else if (lo.Contains("vehicleinterior")) next[i] = sharedMats["Mat_VehicleInterior"];
                            else if (lo.Contains("dashboard")) next[i] = sharedMats["Mat_Dashboard"];
                            else if (lo.Contains("chrome")) next[i] = sharedMats["Mat_ChromeTrim"];
                            else if (lo.Contains("fluorescent")) next[i] = sharedMats["Mat_FluorescentEmissive"];
                            else if (lo.Contains("accessled")) next[i] = sharedMats["Mat_AccessLED"];
                            else if (lo.Contains("paper")) next[i] = sharedMats["Mat_SignPaper"];
                            else if (lo.Contains("rubber") || lo.Contains("tire")) next[i] = sharedMats["Mat_RubberTire"];
                            else if (lo.Contains("fabric")) next[i] = sharedMats["Mat_WornFabric"];
                            else if (lo.Contains("peeling")) next[i] = sharedMats["Mat_PeelingMetal"];
                            else if (lo.Contains("rust")) next[i] = sharedMats["Mat_RustedSteel"];
                            else if (lo.Contains("moss")) next[i] = sharedMats["Mat_MossyConcrete"];
                            else if (lo.Contains("wet")) next[i] = sharedMats["Mat_WetConcrete"];
                            else if (lo.Contains("wood")) next[i] = sharedMats["Mat_WeatheredWood"];
                            else if (lo.Contains("ivy")) next[i] = sharedMats["Mat_IvyLeaf"];
                            else if (lo.Contains("checkpointsign") || lo.Contains("roadsign")) next[i] = sharedMats["Mat_CheckpointSign"];
                            else if (lo.Contains("sign")) next[i] = sharedMats["Mat_FacilitySign"];
                            else next[i] = sharedMats["Mat_BrutalistConcrete"];
                        }
                    }
                    r.sharedMaterials = next;
                }

                // Disable shadow casting on tiny low ground undergrowth (Contact Shadows + SSAO ground them cleanly at 0 GPU shadow cost)
                bool isSmallGroundVeg = assetName == "Foliage_GrassA" || assetName == "Foliage_GrassB" ||
                                        assetName == "Foliage_RoadWeed" || assetName == "Foliage_MossCluster" ||
                                        assetName == "Foliage_DryBranches" || assetName == "Foliage_BroadleafNettle" ||
                                        assetName == "Foliage_Fern" || assetName == "Foliage_ShrubC" || assetName == "Foliage_ShrubD";
                if (isSmallGroundVeg)
                {
                    foreach (var r in renderers)
                        r.shadowCastingMode = ShadowCastingMode.Off;
                }

                // Configure LODGroup with smooth lossless transitions & no shadow casting on distant LOD2
                var lod0 = renderers.Where(r => r.name.EndsWith("_LOD0")).ToArray();
                var lod1 = renderers.Where(r => r.name.EndsWith("_LOD1")).ToArray();
                var lod2 = renderers.Where(r => r.name.EndsWith("_LOD2")).ToArray();
                foreach (var r in lod2) r.shadowCastingMode = ShadowCastingMode.Off;

                // Re-center Tree/Stump/Root/Snag pivot directly on actual trunk-base centroid (fixes asymmetric crown offsets!)
                if (colMode == ColliderMode.TreeTrunk && lod0.Length > 0)
                {
                    var mf0 = lod0[0].GetComponent<MeshFilter>();
                    if (mf0 != null && mf0.sharedMesh != null && mf0.sharedMesh.isReadable)
                    {
                        var verts = mf0.sharedMesh.vertices;
                        var l2r = inst.transform.worldToLocalMatrix * lod0[0].transform.localToWorldMatrix;
                        float minY = float.MaxValue;
                        for (int vi = 0; vi < verts.Length; vi++)
                        {
                            float vy = l2r.MultiplyPoint3x4(verts[vi]).y;
                            if (vy < minY) minY = vy;
                        }
                        double sx = 0, sz = 0;
                        int cnt = 0;
                        var basePts = new List<Vector2>(256);
                        float cutY = minY + 0.85f;
                        for (int vi = 0; vi < verts.Length; vi++)
                        {
                            Vector3 vp = l2r.MultiplyPoint3x4(verts[vi]);
                            if (vp.y <= cutY)
                            {
                                sx += vp.x;
                                sz += vp.z;
                                cnt++;
                                basePts.Add(new Vector2(vp.x, vp.z));
                            }
                        }
                        if (cnt > 0)
                        {
                            float bcx = (float)(sx / cnt);
                            float bcz = (float)(sz / cnt);
                            Vector3 shift = new Vector3(-bcx, -minY, -bcz);
                            foreach (Transform child in inst.transform)
                                child.localPosition += shift;
                            var dists = basePts.Select(bp => Vector2.Distance(bp, new Vector2(bcx, bcz))).OrderBy(d => d).ToList();
                            float p90 = dists[Mathf.Clamp((int)(dists.Count * 0.90f), 0, dists.Count - 1)];
                            PrefabFootprintRadius[assetName] = Mathf.Clamp(p90, 0.5f, 2.6f);
                            Debug.Log($"[TreePivot] {assetName} shifted ({shift.x:F2},{shift.y:F2},{shift.z:F2}) baseR={PrefabFootprintRadius[assetName]:F2}m");
                        }
                    }
                }

                if (lod0.Length > 0 && (lod1.Length > 0 || lod2.Length > 0))
                {
                    var group = inst.GetComponent<LODGroup>() ?? inst.AddComponent<LODGroup>();
                    var levels = new List<LOD> { new LOD(0.30f, lod0.Cast<Renderer>().ToArray()) };
                    if (lod1.Length > 0) levels.Add(new LOD(0.12f, lod1.Cast<Renderer>().ToArray()));
                    if (lod2.Length > 0) levels.Add(new LOD(0.02f, lod2.Cast<Renderer>().ToArray()));
                    group.SetLODs(levels.ToArray());
                    group.RecalculateBounds();
                }

                var colTargets = lod0.Length > 0 ? lod0 : renderers;
                if (colMode == ColliderMode.MeshNonConvex)
                {
                    foreach (var r in colTargets)
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        var mc = r.gameObject.AddComponent<MeshCollider>();
                        mc.sharedMesh = mf.sharedMesh;
                        mc.convex = false;
                    }
                }
                else if (colMode == ColliderMode.MeshConvex)
                {
                    var r = lod2.FirstOrDefault() ?? lod1.FirstOrDefault() ?? colTargets.FirstOrDefault();
                    var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                    if (mf != null && mf.sharedMesh != null)
                    {
                        var mc = inst.AddComponent<MeshCollider>();
                        mc.sharedMesh = mf.sharedMesh;
                        mc.convex = true;
                    }
                }
                else if (colMode == ColliderMode.TreeTrunk)
                {
                    if (assetName.Contains("FallenLog") || assetName.Contains("ExposedRoots") || assetName.Contains("RootCluster"))
                    {
                        // Soft low root/log collider or convex hull on LOD2
                        var r = lod2.FirstOrDefault() ?? lod1.FirstOrDefault() ?? colTargets.FirstOrDefault();
                        var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                        if (mf != null && mf.sharedMesh != null && assetName.Contains("FallenLog"))
                        {
                            var mc = inst.AddComponent<MeshCollider>();
                            mc.sharedMesh = mf.sharedMesh;
                            mc.convex = true;
                        }
                    }
                    else if (!assetName.Contains("Sapling"))
                    {
                        var b = ComputeBounds(colTargets);
                        var cap = inst.AddComponent<CapsuleCollider>();
                        float trunkR = Mathf.Clamp(Mathf.Min(b.size.x, b.size.z) * 0.08f, 0.16f, 0.42f);
                        cap.radius = trunkR;
                        cap.height = Mathf.Max(2.0f, b.size.y * 0.50f);
                        cap.center = new Vector3(0f, cap.height * 0.5f, 0f);
                    }
                }
                else if (colMode == ColliderMode.Box)
                {
                    if (!assetName.Contains("RoadSign") && !assetName.Contains("IndustrialPipes") &&
                        !assetName.Contains("WallClock") && !assetName.Contains("Clipboard") &&
                        !assetName.Contains("WallSconce") && !assetName.Contains("SecurityCam") &&
                        !assetName.Contains("LabGlassware") && !assetName.Contains("BreakerBox"))
                    {
                        var b = ComputeBounds(colTargets);
                        var bc = inst.AddComponent<BoxCollider>();
                        bc.center = inst.transform.InverseTransformPoint(b.center);
                        bc.size = b.size;
                    }
                }

                bool staticObj = !windSway || assetName.Contains("Stump") || assetName.Contains("Snag") || assetName.Contains("Fallen") || assetName.Contains("Root") || assetName.Contains("DryBranches") || assetName.Contains("Moss");
                if (staticObj)
                {
                    GameObjectUtility.SetStaticEditorFlags(inst, StaticEditorFlags.ContributeGI | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic);
                }
                else
                {
                    var wm = inst.AddComponent<EnvironmentWindMotion>();
                    if (assetName.StartsWith("Tree_"))
                        wm.Configure(0.75f, 0.58f);
                    else if (assetName.Contains("Grass") || assetName.Contains("Weed") || assetName.Contains("Nettle"))
                        wm.Configure(2.4f, 1.25f);
                    else if (assetName.Contains("Ivy"))
                        wm.Configure(1.2f, 0.90f);
                    else
                        wm.Configure(1.4f, 0.95f);
                }

                string prefabPath = $"{prefabDir}/{assetName}.prefab";
                var saved = PrefabUtility.SaveAsPrefabAsset(inst, prefabPath);
                UnityEngine.Object.DestroyImmediate(inst);
                if (saved != null) PrefabCache[assetName] = saved;
            }
        }

        private static Bounds ComputeBounds(MeshRenderer[] rs)
        {
            if (rs.Length == 0) return new Bounds(Vector3.up * 0.5f, Vector3.one);
            var b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            return b;
        }

        private static float DistanceToPolyline(Vector2 p, Vector2[] pts)
        {
            float best = float.MaxValue;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Vector2 a = pts[i], b = pts[i + 1];
                Vector2 ab = b - a;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-4f));
                float d = Vector2.Distance(p, a + ab * t);
                if (d < best) best = d;
            }
            return best;
        }

        private static float Fbm(float x, float z, int octaves = 5)
        {
            float sum = 0f, amp = 0.5f, freq = 1f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += Mathf.PerlinNoise(x * freq + 17.3f, z * freq + 41.7f) * amp;
                norm += amp;
                amp *= 0.5f;
                freq *= 2.04f;
            }
            return sum / norm;
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-4f));
            return t * t * (3f - 2f * t);
        }

        private static float SampleTargetWorldHeight(float wx, float wz)
        {
            float baseH = 1.6f + Fbm(wx * 0.034f, wz * 0.034f, 5) * 3.4f + (Fbm(wx * 0.13f, wz * 0.13f, 3) - 0.5f) * 0.85f;

            float edge = Mathf.Max(Mathf.Abs(wx), Mathf.Abs(wz));
            float rimT = SmoothRange(34f, 50f, edge);
            baseH += rimT * rimT * 5.2f;

            float roadDist = DistanceToPolyline(new Vector2(wx, wz), RoadWaypoints);
            float roadBlend = 1f - SmoothRange(2.4f, 7.2f, roadDist);
            float roadTargetH = Mathf.Lerp(1.65f, 2.30f, Mathf.InverseLerp(-36f, 12f, (wx + wz) * 0.5f));
            baseH = Mathf.Lerp(baseH, roadTargetH, roadBlend);

            float cpDist = Vector2.Distance(new Vector2(wx, wz), CheckpointCenter);
            float cpBlend = 1f - SmoothRange(4.5f, 9.5f, cpDist);
            baseH = Mathf.Lerp(baseH, 2.05f, cpBlend);

            Vector2 fcLocal = new Vector2(wx - FacilityCenter.x, wz - FacilityCenter.y);
            float fcBox = Mathf.Max(Mathf.Abs(fcLocal.x) - 16.5f, Mathf.Abs(fcLocal.y) - 13.5f);
            float fcBlend = 1f - SmoothRange(0f, 8.5f, Mathf.Max(0f, fcBox));
            baseH = Mathf.Lerp(baseH, 2.32f, fcBlend);

            float ctDist = Vector2.Distance(new Vector2(wx, wz), CourtyardCenter);
            float ctBlend = 1f - SmoothRange(6.5f, 12f, ctDist);
            baseH = Mathf.Lerp(baseH, 2.30f, ctBlend);

            return Mathf.Clamp(baseH, 0.2f, 13.8f);
        }

        private static TerrainData BuildTerrainData()
        {
            const int hRes = 513;
            const int aRes = 512;
            const float worldSize = 100f;
            const float maxH = 14f;

            var td = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainAssetPath);
            if (td == null)
            {
                td = new TerrainData();
                AssetDatabase.CreateAsset(td, TerrainAssetPath);
            }
            td.heightmapResolution = hRes;
            td.alphamapResolution = aRes;
            td.baseMapResolution = 1024;
            td.size = new Vector3(worldSize, maxH, worldSize);

            float[,] heights = new float[hRes, hRes];
            for (int y = 0; y < hRes; y++)
            {
                float wz = (y / (float)(hRes - 1)) * worldSize - worldSize * 0.5f;
                for (int x = 0; x < hRes; x++)
                {
                    float wx = (x / (float)(hRes - 1)) * worldSize - worldSize * 0.5f;
                    heights[y, x] = SampleTargetWorldHeight(wx, wz) / maxH;
                }
            }
            td.SetHeights(0, 0, heights);

            var layers = new TerrainLayer[GroundLayerNames.Length];
            for (int i = 0; i < GroundLayerNames.Length; i++)
            {
                string lname = GroundLayerNames[i];
                string lp = $"{LayerFolder}/{lname}.terrainlayer";
                var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(lp);
                if (layer == null)
                {
                    layer = new TerrainLayer();
                    AssetDatabase.CreateAsset(layer, lp);
                }
                layer.diffuseTexture = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Textures/Environment/Ground/{lname}_Albedo.png");
                layer.normalMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Textures/Environment/Ground/{lname}_Normal.png");
                layer.maskMapTexture = AssetDatabase.LoadAssetAtPath<Texture2D>($"Assets/Textures/Environment/Ground/{lname}_MaskMap.png");
                // Tighter texel density for razor-sharp close-up leaves, pebbles, mud, moss, and asphalt cracks!
                layer.tileSize = (i >= 7 && i <= 10) ? new Vector2(3.6f, 3.6f) : new Vector2(4.0f, 4.0f);
                layer.normalScale = 1.35f;
                layer.smoothness = 0f;
                layer.metallic = 0f;
                layer.diffuseRemapMin = Vector4.zero;
                if (i == 7 || i == 9) // Road Asphalt & Wet Concrete — drenched storm-soaked mirror sheen
                {
                    layer.diffuseRemapMax = new Vector4(0.50f, 0.54f, 0.58f, 1f);
                    layer.maskMapRemapMin = new Vector4(0f, 0f, 0f, 0.78f);
                    layer.maskMapRemapMax = new Vector4(1f, 1f, 1f, 0.98f);
                }
                else if (i == 1 || i == 8 || i == 10) // Wet Mud, Old Concrete & Mossy Concrete
                {
                    layer.diffuseRemapMax = new Vector4(0.62f, 0.65f, 0.68f, 1f);
                    layer.maskMapRemapMin = new Vector4(0f, 0f, 0f, 0.58f);
                    layer.maskMapRemapMax = new Vector4(1f, 1f, 1f, 0.92f);
                }
                else // Damp Forest Soil / Leaves / Rocks
                {
                    layer.diffuseRemapMax = new Vector4(0.78f, 0.81f, 0.84f, 1f);
                    layer.maskMapRemapMin = new Vector4(0f, 0f, 0f, 0.30f);
                    layer.maskMapRemapMax = new Vector4(1f, 1f, 1f, 0.72f);
                }
                EditorUtility.SetDirty(layer);
                layers[i] = layer;
            }
            td.terrainLayers = layers;

            float[,,] alpha = new float[aRes, aRes, layers.Length];
            for (int y = 0; y < aRes; y++)
            {
                float nz = y / (float)(aRes - 1);
                float wz = nz * worldSize - worldSize * 0.5f;
                for (int x = 0; x < aRes; x++)
                {
                    float nx = x / (float)(aRes - 1);
                    float wx = nx * worldSize - worldSize * 0.5f;
                    float steep = td.GetSteepness(nx, nz);

                    float n1 = Fbm(wx * 0.09f, wz * 0.09f, 4);
                    float n2 = Fbm(wx * 0.22f + 33f, wz * 0.22f, 3);
                    float n3 = Fbm(wx * 0.05f - 21f, wz * 0.05f, 4);

                    float[] w = new float[12];
                    w[0] = 0.42f + n1 * 0.35f;                          // DampSoil
                    w[1] = Mathf.Clamp01((0.40f - n3) * 3.0f) * 0.90f;  // WetMud
                    w[2] = Mathf.Clamp01((n3 - 0.58f) * 2.5f) * 0.40f;  // DryEarth
                    w[3] = Mathf.Clamp01((n1 - 0.36f) * 2.8f) * 0.95f;  // MossySoil
                    w[4] = Mathf.Clamp01((n2 - 0.38f) * 2.8f) * 0.95f;  // FallenLeaves
                    w[11] = Mathf.Clamp01((n2 - 0.58f) * 3.2f) * 0.65f; // RootFloor

                    if (steep > 15f)
                        w[6] = Mathf.Clamp01((steep - 15f) / 16f) * 2.4f;

                    float rd = DistanceToPolyline(new Vector2(wx, wz), RoadWaypoints);
                    if (rd < 4.5f)
                    {
                        float asphaltMask = 1f - SmoothRange(1.65f, 2.35f + (n2 - 0.5f) * 0.55f, rd);
                        float edgeMask = (1f - SmoothRange(1.8f, 4.0f, rd)) * (1f - asphaltMask);
                        w[7] += asphaltMask * 2.8f; // CrackedAsphalt
                        w[9] += asphaltMask * Mathf.Clamp01((0.45f - n1) * 3f) * 1.2f;
                        w[5] += edgeMask * 1.6f; // PebbledDirt
                        w[1] += edgeMask * 0.9f; // WetMud
                        w[4] += edgeMask * 0.6f; // Fallen leaves along road verge
                    }

                    float ctD = Vector2.Distance(new Vector2(wx, wz), CourtyardCenter);
                    float cpD = Vector2.Distance(new Vector2(wx, wz), CheckpointCenter);
                    float padMask = Mathf.Max(
                        1f - SmoothRange(6.5f, 9.8f, ctD),
                        1f - SmoothRange(3.8f, 6.2f, cpD));
                    Vector2 fcL = new Vector2(wx - FacilityCenter.x, wz - FacilityCenter.y);
                    float fcDist = Mathf.Max(Mathf.Abs(fcL.x) - 13.5f, Mathf.Abs(fcL.y) - 10.5f);
                    padMask = Mathf.Max(padMask, 1f - SmoothRange(0f, 3.2f, Mathf.Max(0f, fcDist)));

                    if (padMask > 0.01f)
                    {
                        w[8] += padMask * (1.8f + n2 * 0.6f); // OldConcrete
                        w[9] += padMask * Mathf.Clamp01((0.46f - n1) * 3.0f) * 1.3f; // WetConcrete
                        w[10] += padMask * Mathf.Clamp01((n1 - 0.45f) * 2.6f) * 1.5f; // MossyConcrete
                    }

                    float sum = 0f;
                    for (int k = 0; k < 12; k++) sum += w[k];
                    sum = Mathf.Max(sum, 1e-4f);
                    for (int k = 0; k < 12; k++) alpha[y, x, k] = w[k] / sum;
                }
            }
            td.SetAlphamaps(0, 0, alpha);
            EditorUtility.SetDirty(td);
            return td;
        }

        private static string PickAvailable(System.Random rng, params string[] candidates)
        {
            var avail = candidates.Where(c => PrefabCache.ContainsKey(c)).ToArray();
            if (avail.Length == 0) return null;
            return avail[rng.Next(avail.Length)];
        }

        private static void BuildScene(TerrainData td, List<Material> decalMats, Material puddleMat)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(-34f, 4.0f, -36f);
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 1000f;
            cam.fieldOfView = 52f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<Cinemachine.CinemachineBrain>();
            var hdCam = camGo.AddComponent<HDAdditionalCameraData>();
            hdCam.antialiasing = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            hdCam.taaSharpenStrength = 0.25f;

            // Soft Diffused Nordic Overcast Key Light (9200K pale slate-blue sky glow)
            var sunGo = new GameObject("Sun Light");
            sunGo.transform.rotation = Quaternion.Euler(52f, 148f, 0f);
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.lightUnit = LightUnit.Lux;
            sun.intensity = 5800f;
            sun.useColorTemperature = true;
            sun.colorTemperature = 9200f;
            sun.color = Color.white;
            sun.shadows = LightShadows.Soft;
            var hdSun = sunGo.AddComponent<HDAdditionalLightData>();
            hdSun.EnableShadows(true);
            hdSun.SetShadowResolution(2048);
            hdSun.slopeBias = 0.65f;
            hdSun.normalBias = 0.90f;
            hdSun.affectsVolumetric = true;
            hdSun.volumetricDimmer = 1.15f;
            hdSun.useContactShadow.useOverride = true;
            hdSun.useContactShadow.@override = true;

            // Dedicated electric blue-white lightning directional flash (disabled when idle for 0 GPU cost)
            var boltLightGo = new GameObject("Lightning Light");
            boltLightGo.transform.rotation = Quaternion.Euler(42f, 205f, 0f);
            var boltLight = boltLightGo.AddComponent<Light>();
            boltLight.type = LightType.Directional;
            boltLight.lightUnit = LightUnit.Lux;
            boltLight.intensity = 0f;
            boltLight.useColorTemperature = true;
            boltLight.colorTemperature = 11000f;
            boltLight.color = new Color(0.76f, 0.88f, 1.0f);
            boltLight.shadows = LightShadows.None;
            boltLight.enabled = false;
            var hdBolt = boltLightGo.AddComponent<HDAdditionalLightData>();
            hdBolt.EnableShadows(false);
            hdBolt.affectsVolumetric = true;
            hdBolt.volumetricDimmer = 3.0f;

            var volProfile = CreateVolumeProfile();
            var volGo = new GameObject("Global Volume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = volProfile;

            var windGo = new GameObject("Forest WindZone");
            var wz = windGo.AddComponent<WindZone>();
            wz.mode = WindZoneMode.Directional;
            wz.windMain = 1.15f;
            wz.windTurbulence = 0.75f;
            wz.windPulseMagnitude = 0.60f;
            windGo.transform.rotation = Quaternion.Euler(0f, 55f, 0f);

            var terrainGo = Terrain.CreateTerrainGameObject(td);
            terrainGo.name = "ForestFacilityTerrain";
            terrainGo.transform.position = new Vector3(-50f, 0f, -50f);
            var terrain = terrainGo.GetComponent<Terrain>();
            terrain.heightmapPixelError = 5f;
            terrain.basemapDistance = 45f;
            terrain.shadowCastingMode = ShadowCastingMode.On;
            terrain.drawTreesAndFoliage = true;
            terrain.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
            GameObjectUtility.SetStaticEditorFlags(terrainGo, StaticEditorFlags.ContributeGI | StaticEditorFlags.ReflectionProbeStatic);

            var archRoot = new GameObject("Architecture").transform;
            var propsRoot = new GameObject("IndustrialProps").transform;
            var treesRoot = new GameObject("ForestTrees").transform;
            var rocksRoot = new GameObject("Rocks").transform;
            var foliageRoot = new GameObject("Undergrowth").transform;
            var decalsRoot = new GameObject("Decals").transform;
            var fxRoot = new GameObject("AtmosphereAndAudio").transform;

            // 1. Hero Architecture (yaw=225 faces SW directly toward the approaching road & spawn)
            float facY = terrain.SampleHeight(new Vector3(FacilityCenter.x, 0f, FacilityCenter.y));
            var fac = SpawnPrefab("ResearchFacility_Main", new Vector3(FacilityCenter.x, facY - 0.08f, FacilityCenter.y), Quaternion.Euler(0f, 225f, 0f), Vector3.one, archRoot);
            float cpY = terrain.SampleHeight(new Vector3(CheckpointCenter.x, 0f, CheckpointCenter.y));
            var booth = SpawnPrefab("SecurityCheckpoint_Booth", new Vector3(CheckpointCenter.x, cpY - 0.05f, CheckpointCenter.y), Quaternion.Euler(0f, 225f, 0f), Vector3.one, archRoot);

            if (fac != null)
            {
                Vector3 right = fac.transform.right;
                Vector3 frontDir = fac.transform.forward;
                // Industrial pipes hugging facade side wall (removed window-clipping Foliage_IvyVine to eliminate leaf/glass flicker)
                SpawnPrefab("Prop_IndustrialPipes", fac.transform.position + right * -12.7f + frontDir * 1.5f, fac.transform.rotation * Quaternion.Euler(0f, 90f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_IndustrialPipes", fac.transform.position + right * 12.7f + frontDir * -1.8f, fac.transform.rotation * Quaternion.Euler(0f, 90f, 0f), Vector3.one, propsRoot);
            }

            // 2. Storytelling Props & Photogrammetry Industrial Dressing (ALL strictly outside Facility & Checkpoint OBBs!)
            var rng = new System.Random(2026);
            var placedObstacles = new List<(Vector2 pos, float radius)>();

            GameObject PlaceProp(string name, float x, float z, float yaw, float scale, float footR, float yOff, float colR)
            {
                var go = PlaceGrounded(name, x, z, yaw, scale, terrain, propsRoot, yOff, footR);
                placedObstacles.Add((new Vector2(x, z), colR));
                return go;
            }

            // Road & approach props (well clear of Checkpoint OBB & Facility OBB)
            PlaceProp("Prop_ServiceTruck", -0.8f, 2.4f, 32f, 1.0f, 1.3f, -0.06f, 2.8f);
            PlaceProp("Prop_ConcreteBarrier", -15.8f, -19.2f, 128f, 1.0f, 0.7f, -0.06f, 1.1f);
            PlaceProp("Prop_ConcreteBarrier", -6.8f, -11.4f, 142f, 1.0f, 0.7f, -0.06f, 1.1f);
            PlaceProp("Prop_ConcreteBarrier", 2.0f, 8.8f, 130f, 1.0f, 0.7f, -0.06f, 1.1f);
            PlaceProp("Prop_ConcreteBarrier", 13.6f, 0.6f, 45f, 1.0f, 0.7f, -0.06f, 1.1f);

            // Rusted fences cleanly framing Checkpoint & Facility outer perimeter (zero overlap!)
            PlaceProp("Prop_RustedFence", -17.8f, -9.8f, 45f, 1.0f, 0.9f, -0.06f, 1.3f);
            PlaceProp("Prop_RustedFence", -20.2f, -12.2f, 45f, 1.0f, 0.9f, -0.06f, 1.3f);
            PlaceProp("Prop_RustedFence", -3.8f, -14.8f, 45f, 1.0f, 0.9f, -0.06f, 1.3f);
            PlaceProp("Prop_RustedFence", -1.4f, -17.2f, 45f, 1.0f, 0.9f, -0.06f, 1.3f);
            PlaceProp("Prop_RustedFence", 31.2f, 15.6f, 135f, 1.0f, 0.9f, -0.06f, 1.3f);
            PlaceProp("Prop_RustedFence", 33.6f, 18.0f, 135f, 1.0f, 0.9f, -0.06f, 1.3f);

            // East side service yard props (outside Facility left wing wall!)
            var genGo = PlaceProp("Prop_Generator", 29.8f, 11.2f, 45f, 1.0f, 0.9f, -0.06f, 1.5f);
            if (genGo != null)
            {
                var gbc = genGo.GetComponent<BoxCollider>();
                if (gbc != null)
                {
                    // Fit tightly to solid generator housing (excludes tall thin exhaust pipe Y=1.45..2.20 so player never walks on air)
                    gbc.center = new Vector3(0f, 0.68f, 0f);
                    gbc.size = new Vector3(2.14f, 1.36f, 1.08f);
                }
            }
            PlaceProp("Prop_HVACUnit", 28.8f, 22.8f, 135f, 1.0f, 0.9f, -0.06f, 1.4f);
            var panelGo = PlaceProp("Prop_ElectricPanel", 28.2f, 8.2f, 45f, 1.0f, 0.5f, -0.05f, 0.8f);
            PlaceProp("Prop_RustyBarrel", 30.8f, 13.8f, 88f, 1.0f, 0.35f, -0.04f, 0.5f);

            // Rooftop HVAC units (intentionally elevated on roof slab)
            if (fac != null)
            {
                Vector3 roofBase = fac.transform.position + Vector3.up * 8.92f;
                SpawnPrefab("Prop_HVACUnit", roofBase + fac.transform.right * -6.5f + fac.transform.forward * 3.0f, fac.transform.rotation, Vector3.one, propsRoot);
                SpawnPrefab("Prop_HVACUnit", roofBase + fac.transform.right * 6.5f + fac.transform.forward * -2.2f, fac.transform.rotation, new Vector3(0.9f, 0.9f, 0.9f), propsRoot);
            }

            // Courtyard barrels & wooden crates (well in front of steps & clear of double doors!)
            PlaceProp("Prop_RustyBarrel", 10.6f, 4.4f, 20f, 1.0f, 0.35f, -0.04f, 0.45f);
            PlaceProp("Prop_RustyBarrel", 11.6f, 4.8f, 115f, 0.98f, 0.35f, -0.04f, 0.45f);
            var tipped = PlaceGrounded("Prop_RustyBarrel", 9.6f, 5.2f, 65f, 1.0f, terrain, propsRoot, 0.25f, 0.35f);
            if (tipped != null) { tipped.transform.Rotate(82f, 0f, 0f); }
            placedObstacles.Add((new Vector2(9.6f, 5.2f), 0.6f));
            PlaceProp("Prop_RustyBarrel", -14.8f, -10.8f, 42f, 1.0f, 0.35f, -0.04f, 0.45f);

            var crateA = PlaceGrounded("Prop_WoodenCrate", 3.6f, 11.6f, 40f, 1.0f, terrain, propsRoot, -0.04f, 0.45f);
            PlaceProp("Prop_WoodenCrate", 4.7f, 10.8f, 52f, 0.95f, 0.45f, -0.04f, 0.6f);
            if (crateA != null)
            {
                var topCrate = SpawnPrefab("Prop_WoodenCrate", crateA.transform.position + Vector3.up * 0.34f, Quaternion.Euler(0f, 58f, 0f), Vector3.one * 0.85f, propsRoot);
                if (topCrate != null) topCrate.name = "Prop_WoodenCrate_Stacked";
            }
            placedObstacles.Add((new Vector2(3.6f, 11.6f), 0.7f));
            PlaceProp("Prop_WoodenCrate", -10.8f, -11.4f, 38f, 1.0f, 0.45f, -0.04f, 0.65f);

            PlaceProp("Prop_ElectricPanel", -8.2f, -3.2f, 135f, 0.95f, 0.45f, -0.04f, 0.7f);

            // Lamp posts cleanly outside pillars/roofs
            PlaceProp("Prop_LampPost", -24.5f, -21.0f, -45f, 1.0f, 0.4f, -0.08f, 0.6f);
            PlaceProp("Prop_LampPost", -15.2f, -14.2f, 135f, 1.0f, 0.4f, -0.08f, 0.6f);
            PlaceProp("Prop_LampPost", 1.8f, 12.6f, -45f, 1.0f, 0.4f, -0.08f, 0.6f);
            PlaceProp("Prop_LampPost", 15.2f, 1.8f, 135f, 1.0f, 0.4f, -0.08f, 0.6f);
            PlaceProp("Prop_RoadSign", -28.8f, -25.8f, 225f, 1.0f, 0.35f, -0.08f, 0.5f);
            PlaceProp("Prop_RoadSign", -5.2f, -4.0f, 225f, 1.0f, 0.35f, -0.08f, 0.5f);

            // Guard booth & facility interior/exterior dressing (exact Blender->Unity transform B2U!)
            Vector3 B2U(Transform t, float bx, float by, float bz) => t.TransformPoint(new Vector3(-bx, bz, -by));

            if (booth != null)
            {
                var bt = booth.transform;
                var br = bt.rotation;
                // Booth floor top is z=0.17; desk top is 0.17 + 0.79 = 0.96
                SpawnPrefab("Prop_SecurityDesk", B2U(bt, 0.45f, -0.92f, 0.17f), br * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_CRTMonitor", B2U(bt, 0.15f, -0.96f, 0.96f), br * Quaternion.Euler(0f, 16f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_Clipboard", B2U(bt, 0.95f, -0.84f, 0.965f), br * Quaternion.Euler(0f, 162f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_OfficeChairPH", B2U(bt, 0.42f, 0.10f, 0.17f), br * Quaternion.Euler(0f, 22f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_FilingCabinet", B2U(bt, 1.32f, 1.14f, 0.17f), br * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_MetalShelf", B2U(bt, -1.04f, 1.14f, 0.17f), br * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_WallClock", B2U(bt, 0.12f, 1.60f, 2.24f), br * Quaternion.Euler(0f, 0f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_BreakerBox", B2U(bt, -1.78f, 1.12f, 1.42f), br * Quaternion.Euler(0f, 90f, 0f), Vector3.one, propsRoot);
                // Exterior booth security cams & doorway sconce (aligned precisely to CCTV pole arm tip!)
                SpawnPrefab("Prop_SecurityCam", B2U(bt, 2.92f, 0.85f, 4.04f), br * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_SecurityCam", B2U(bt, 2.18f, -1.76f, 2.75f), br * Quaternion.Euler(0f, 210f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_WallSconce", B2U(bt, -2.26f, 0.25f, 2.48f), br * Quaternion.Euler(0f, -90f, 0f), Vector3.one * 0.55f, propsRoot);
            }
            else
            {
                PlaceGrounded("Prop_DeskMonitor", -11.5f, -6.8f, 45f, 1.0f, terrain, propsRoot, 0.80f, 0.25f);
                var chair = PlaceGrounded("Prop_OfficeChair", -11.0f, -5.8f, 165f, 1.0f, terrain, propsRoot, -0.02f, 0.35f);
                if (chair != null) chair.transform.Rotate(12f, 0f, -18f);
            }

            if (fac != null)
            {
                var ft = fac.transform;
                var fr = ft.rotation;
                // Ground-floor lobby interior visible through REAL front windows & glass entrance sidelights!
                // Floor top z=0.40, reception desk top z=1.47
                SpawnPrefab("Prop_CRTMonitor", B2U(ft, -0.35f, -5.2f, 1.47f), fr * Quaternion.Euler(0f, 175f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_Clipboard", B2U(ft, -1.45f, -5.1f, 1.475f), fr * Quaternion.Euler(0f, 148f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_LabGlassware", B2U(ft, -2.5f, -4.3f, 1.47f), fr * Quaternion.Euler(0f, 90f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_OfficeChairPH", B2U(ft, -0.8f, -3.95f, 0.40f), fr * Quaternion.Euler(0f, 15f, 0f), Vector3.one, propsRoot);
                var tippedFacChair = SpawnPrefab("Prop_OfficeChairPH", B2U(ft, 4.8f, -5.2f, 0.40f), fr * Quaternion.Euler(0f, 65f, 78f), Vector3.one, propsRoot);
                if (tippedFacChair != null) tippedFacChair.name = "Prop_OfficeChairPH_Tipped";
                SpawnPrefab("Prop_MetalShelf", B2U(ft, -8.8f, -3.0f, 0.40f), fr * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_MetalShelf", B2U(ft, 8.8f, -3.0f, 0.40f), fr * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_FilingCabinet", B2U(ft, -6.8f, -3.0f, 0.40f), fr * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_FilingCabinet", B2U(ft, 6.8f, -3.0f, 0.40f), fr * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_BreakerBox", B2U(ft, -3.8f, -2.44f, 1.55f), fr * Quaternion.Euler(0f, 180f, 0f), Vector3.one, propsRoot);
                // Outside entrance camera & side service sconce
                SpawnPrefab("Prop_SecurityCam", B2U(ft, 3.0f, -11.5f, 3.45f), fr * Quaternion.Euler(0f, 195f, 0f), Vector3.one, propsRoot);
                SpawnPrefab("Prop_WallSconce", B2U(ft, -12.75f, -3.0f, 2.38f), fr * Quaternion.Euler(0f, -90f, 0f), Vector3.one * 0.65f, propsRoot);
            }

            // Overgrown weeds/moss/grass hugging the abandoned SUV tires & undercarriage!
            (float dx, float dz, string vn, float sc)[] suvFoliage =
            {
                (-1.05f, 1.55f, "Foliage_RoadWeed", 2.3f),
                (1.15f, 1.40f, "Foliage_GrassA", 2.0f),
                (-1.10f, -1.65f, "Foliage_MossCluster", 3.4f),
                (1.10f, -1.35f, "Foliage_RoadWeed", 2.1f),
                (0.0f, 2.75f, "Foliage_GrassB", 1.85f),
                (-0.45f, -2.80f, "Foliage_GrassA", 1.9f),
            };
            Quaternion suvRot = Quaternion.Euler(0f, 32f, 0f);
            foreach (var sf in suvFoliage)
            {
                Vector3 wp = new Vector3(-0.8f, 0f, 2.4f) + suvRot * new Vector3(sf.dx, 0f, sf.dz);
                PlaceGrounded(sf.vn, wp.x, wp.z, (float)(rng.NextDouble() * 360.0), sf.sc, terrain, foliageRoot, -0.03f, 0.25f);
            }

            // 3. 8+ Distinct Photogrammetry Tree Species (lush full-canopy core + conifer rim)
            string[] lushTrees =
            {
                "Tree_BroadleafOak", "Tree_LushOakB", "Tree_LushOakB",
                "Tree_LushCanopyC", "Tree_LushCanopyC", "Tree_ForestSmall",
                "Tree_FirMature", "Tree_FirMature", "Tree_FirSapling",
            };
            string[] outerRimTrees =
            {
                "Tree_PineMature", "Tree_PineSapling", "Tree_FirMature",
                "Tree_BroadleafOak", "Tree_LushOakB", "Tree_LushCanopyC",
            };
            string[] deadAndRoots =
            {
                "Tree_MossyStump", "Tree_MossyStump", "Tree_ExposedRoots", "Tree_ExposedRoots",
                "Tree_RootCluster", "Tree_FallenLog", "Tree_DeadSnagA", "Tree_DeadSnagB",
            };
            var treeAnchors = new List<Vector2>();

            float ScaleForTree(string pick, float baseScale)
            {
                if (pick == "Tree_BroadleafOak") return baseScale * 1.80f;
                if (pick == "Tree_LushOakB") return baseScale * 1.95f;
                if (pick == "Tree_LushCanopyC") return baseScale * 2.25f;
                if (pick == "Tree_ForestSmall") return baseScale * 1.58f;
                if (pick == "Tree_FirSapling" || pick == "Tree_PineSapling") return baseScale * 0.88f;
                return baseScale;
            }

            bool CollidesObstacle(Vector2 p, float r)
            {
                if (IsInsideFacilityOBB(p, r) || IsInsideCheckpointOBB(p, r)) return true;
                for (int i = 0; i < placedObstacles.Count; i++)
                    if (Vector2.Distance(placedObstacles[i].pos, p) < placedObstacles[i].radius + r) return true;
                return false;
            }

            float TreeFootR(string pick, float scale)
            {
                float raw = PrefabFootprintRadius.TryGetValue(pick, out var r) ? r : 1.35f;
                return Mathf.Clamp(Mathf.Max(raw * scale, 1.6f), 1.6f, 3.0f);
            }

            // Curated hero framing trees — framing Checkpoint, left skyline & filling the previously bare right hillside (ALL >= 6.5m off road!)
            (string[] names, float x, float z, float s)[] framing =
            {
                (new[] {"Tree_FirMature"}, -27.5f, -16.5f, 1.05f),
                (new[] {"Tree_LushOakB", "Tree_BroadleafOak"}, -18.5f, -31.5f, 1.05f),
                (new[] {"Tree_BroadleafOak", "Tree_LushCanopyC"}, -24.0f, -35.5f, 1.02f),
                (new[] {"Tree_FirSapling"}, -32.0f, -22.5f, 1.05f),
                (new[] {"Tree_LushCanopyC", "Tree_BroadleafOak"}, -9.5f, 12.5f, 1.08f),
                (new[] {"Tree_LushOakB"}, -17.8f, 1.5f, 1.04f),
                (new[] {"Tree_FirMature"}, -13.2f, 5.2f, 0.96f),
                // Right hillside (SE of road, directly facing player at spawn/checkpoint)
                (new[] {"Tree_LushOakB"}, -4.2f, -18.5f, 1.06f),
                (new[] {"Tree_LushCanopyC"}, 1.5f, -15.5f, 1.08f),
                (new[] {"Tree_FirMature"}, 5.5f, -10.5f, 1.12f),
                (new[] {"Tree_BroadleafOak"}, -10.5f, -24.0f, 1.04f),
                (new[] {"Tree_ForestSmall"}, 9.5f, -6.5f, 1.08f),
                (new[] {"Tree_FirMature"}, 14.5f, -11.5f, 1.06f),
                (new[] {"Tree_LushOakB"}, 2.5f, -23.5f, 1.10f),
                (new[] {"Tree_FirSapling"}, -1.5f, -12.8f, 1.02f),
                (new[] {"Tree_LushCanopyC"}, 11.5f, -17.5f, 1.10f),
                // Grounded roots, stumps, fallen logs & single dramatic distant snag
                (new[] {"Tree_MossyStump"}, -31.5f, -19.5f, 1.0f),
                (new[] {"Tree_MossyStump"}, -6.5f, -17.0f, 1.08f),
                (new[] {"Tree_ExposedRoots"}, -2.5f, -15.5f, 1.05f),
                (new[] {"Tree_ExposedRoots"}, 4.0f, -12.8f, 1.05f),
                (new[] {"Tree_FallenLog"}, 22.0f, -1.5f, 0.95f),
                (new[] {"Tree_FallenLog"}, 6.5f, -16.5f, 1.05f),
                (new[] {"Tree_DeadSnagA", "Tree_DeadSnagB"}, -1.5f, 17.5f, 1.0f),
            };
            foreach (var f in framing)
            {
                string pick = PickAvailable(rng, f.names);
                if (pick == null) continue;
                Vector2 fp = new Vector2(f.x, f.z);
                if (IsInsideReservedClearZone(fp, 6.5f, 7.5f, 9.8f) || CollidesObstacle(fp, 1.4f)) continue;
                float sc = ScaleForTree(pick, f.s);
                PlaceGrounded(pick, f.x, f.z, (float)(rng.NextDouble() * 360.0), sc, terrain, treesRoot, -0.35f, TreeFootR(pick, sc));
                treeAnchors.Add(fp);
                placedObstacles.Add((fp, 1.35f));
            }

            // Perimeter ring concealing the 100x100m map edge (conifer skyline + lush oaks)
            for (int i = 0; i < 48; i++)
            {
                float ang = (i / 48f) * Mathf.PI * 2f;
                float r = Mathf.Lerp(39.0f, 46.5f, (float)rng.NextDouble());
                float x = Mathf.Clamp(Mathf.Cos(ang) * r, -47f, 47f);
                float z = Mathf.Clamp(Mathf.Sin(ang) * r, -47f, 47f);
                Vector2 p = new Vector2(x, z);
                if (DistanceToPolyline(p, RoadWaypoints) < 6.8f || Vector2.Distance(p, new Vector2(-34f, -34f)) < 8.5f || CollidesObstacle(p, 1.7f)) continue;
                string pick = PickAvailable(rng, outerRimTrees);
                if (pick != null)
                {
                    float sc = ScaleForTree(pick, Mathf.Lerp(0.95f, 1.28f, (float)rng.NextDouble()));
                    PlaceGrounded(pick, x, z, (float)(rng.NextDouble() * 360.0), sc, terrain, treesRoot, -0.35f, TreeFootR(pick, sc));
                    treeAnchors.Add(p);
                    placedObstacles.Add((p, 1.45f));
                }
            }

            // Dense natural multi-species forest around basin (~85% lush canopy within 26m of playable corridor, pines on outer rim!)
            int placedTrees = 0;
            for (int tries = 0; tries < 2000 && placedTrees < 108; tries++)
            {
                float x = (float)(rng.NextDouble() * 88.0 - 44.0);
                float z = (float)(rng.NextDouble() * 88.0 - 44.0);
                Vector2 p = new Vector2(x, z);
                if (IsInsideReservedClearZone(p, 6.5f, 7.5f, 9.8f) || CollidesObstacle(p, 1.85f)) continue;
                if (treeAnchors.Any(a => Vector2.Distance(a, p) < 4.4f)) continue;

                float distCore = Mathf.Min(
                    DistanceToPolyline(p, RoadWaypoints),
                    Mathf.Min(Vector2.Distance(p, CheckpointCenter), Vector2.Distance(p, FacilityCenter)));
                bool useLush = distCore <= 26f ? (rng.NextDouble() < 0.85) : (rng.NextDouble() < 0.55);
                string pick = PickAvailable(rng, useLush ? lushTrees : outerRimTrees);
                if (pick == null) break;
                float scale = ScaleForTree(pick, Mathf.Lerp(0.84f, 1.22f, (float)rng.NextDouble()));
                PlaceGrounded(pick, x, z, (float)(rng.NextDouble() * 360.0), scale, terrain, treesRoot, -0.35f, TreeFootR(pick, scale));
                treeAnchors.Add(p);
                placedObstacles.Add((p, 1.40f));
                placedTrees++;
            }

            // Scattered stumps, exposed roots, fallen logs (favoring living forest floor detail over bare dead snags)
            for (int i = 0; i < 34; i++)
            {
                string pick = PickAvailable(rng, deadAndRoots);
                if (pick == null) break;
                Vector2 anc = treeAnchors.Count > 0 ? treeAnchors[rng.Next(treeAnchors.Count)] : Vector2.zero;
                float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
                float dist = Mathf.Lerp(1.8f, 3.4f, (float)rng.NextDouble());
                Vector2 p = anc + new Vector2(Mathf.Cos(ang) * dist, Mathf.Sin(ang) * dist);
                if (Mathf.Abs(p.x) > 46f || Mathf.Abs(p.y) > 46f) continue;
                if (IsInsideReservedClearZone(p, 6.5f, 7.5f, 9.8f) || CollidesObstacle(p, 1.15f)) continue;
                float sc = Mathf.Lerp(0.82f, 1.22f, (float)rng.NextDouble());
                PlaceGrounded(pick, p.x, p.y, (float)(rng.NextDouble() * 360.0), sc, terrain, treesRoot, -0.35f, TreeFootR(pick, sc));
                placedObstacles.Add((p, 0.95f));
            }

            // 4. Photogrammetry Rocks (5 distinct sets + extra mossy boulders & stones on right hillside & road verges!)
            string[] rockNames = { "Rock_MossSetA", "Rock_MossSetB", "Rock_Boulder", "Rock_Cracked", "Rock_Cliff" };
            var rockAnchors = new List<Vector2>();

            (float x, float z, string name, float sc)[] hillsideRocks =
            {
                (-16.5f, -24.5f, "Rock_MossSetA", 1.15f),
                (-12.0f, -20.5f, "Rock_Boulder", 1.05f),
                (-8.5f, -15.5f, "Rock_MossSetB", 0.95f),
                (-3.5f, -11.5f, "Rock_Cracked", 2.8f),
                (1.2f, -9.8f, "Rock_MossSetA", 1.05f),
                (4.8f, -7.2f, "Rock_Boulder", 0.92f),
                (7.8f, -12.5f, "Rock_MossSetB", 1.25f),
                (-19.5f, -28.0f, "Rock_Cracked", 2.6f),
                (-22.8f, -18.2f, "Rock_MossSetA", 1.05f),
                (-1.2f, -19.8f, "Rock_Boulder", 1.18f),
            };
            foreach (var hr in hillsideRocks)
            {
                Vector2 hp = new Vector2(hr.x, hr.z);
                if (!PrefabCache.ContainsKey(hr.name)) continue;
                if (IsInsideReservedClearZone(hp, 3.6f, 6.2f, 7.6f) || CollidesObstacle(hp, 1.4f)) continue;
                PlaceGrounded(hr.name, hr.x, hr.z, (float)(rng.NextDouble() * 360.0), hr.sc, terrain, rocksRoot, -0.22f, 0.9f);
                rockAnchors.Add(hp);
                placedObstacles.Add((hp, 1.15f));
            }

            for (int i = 0; i < 85 && rockAnchors.Count < 54; i++)
            {
                float x = (float)(rng.NextDouble() * 88.0 - 44.0);
                float z = (float)(rng.NextDouble() * 88.0 - 44.0);
                Vector2 p = new Vector2(x, z);
                if (IsInsideReservedClearZone(p, 3.6f, 6.2f, 7.6f) || CollidesObstacle(p, 2.0f)) continue;
                string pick = PickAvailable(rng, rockNames);
                if (pick == null) break;
                float clearR = pick == "Rock_Cliff" ? 5.8f : 2.0f;
                if (CollidesObstacle(p, clearR)) continue;
                float sc = Mathf.Lerp(0.75f, 1.38f, (float)rng.NextDouble());
                if (pick == "Rock_Cliff") sc *= 0.65f;
                else if (pick == "Rock_Cracked") sc *= 3.4f;
                PlaceGrounded(pick, x, z, (float)(rng.NextDouble() * 360.0), sc, terrain, rocksRoot, -0.22f, 1.0f);
                rockAnchors.Add(p);
                placedObstacles.Add((p, pick == "Rock_Cliff" ? 5.2f : 1.3f));
            }

            // 5. Dense 11-Species Photogrammetry Undergrowth & Ground Debris (~950 GPU-instanced shadow-off clusters)
            string[] foliageNames =
            {
                "Foliage_Fern", "Foliage_Fern", "Foliage_Fern",
                "Foliage_GrassA", "Foliage_GrassB", "Foliage_GrassA",
                "Foliage_ShrubA", "Foliage_ShrubB",
                "Foliage_ShrubC", "Foliage_ShrubC",
                "Foliage_ShrubD", "Foliage_ShrubD",
                "Foliage_BroadleafNettle",
                "Foliage_RoadWeed",
                "Foliage_MossCluster", "Foliage_MossCluster",
                "Foliage_DryBranches",
            };
            int placedVeg = 0;
            for (int i = 0; i < 1280 && placedVeg < 950; i++)
            {
                Vector2 p;
                if (i < 340 && treeAnchors.Count > 0)
                {
                    // Dense ferns, shrubs & moss clusters carpeting tree roots
                    var anc = treeAnchors[rng.Next(treeAnchors.Count)];
                    float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
                    float dist = Mathf.Lerp(0.8f, 4.6f, (float)rng.NextDouble());
                    p = anc + new Vector2(Mathf.Cos(ang) * dist, Mathf.Sin(ang) * dist);
                }
                else if (i < 520 && rockAnchors.Count > 0)
                {
                    var anc = rockAnchors[rng.Next(rockAnchors.Count)];
                    float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
                    float dist = Mathf.Lerp(0.75f, 3.0f, (float)rng.NextDouble());
                    p = anc + new Vector2(Mathf.Cos(ang) * dist, Mathf.Sin(ang) * dist);
                }
                else if (i < 740)
                {
                    // Lush road-bank undergrowth along BOTH edges
                    int seg = rng.Next(RoadWaypoints.Length - 1);
                    Vector2 rp = Vector2.Lerp(RoadWaypoints[seg], RoadWaypoints[seg + 1], (float)rng.NextDouble());
                    float side = rng.NextDouble() < 0.5 ? -1f : 1f;
                    float off = Mathf.Lerp(1.85f, 4.6f, (float)rng.NextDouble());
                    Vector2 perp = new Vector2(-0.71f, 0.71f) * side;
                    p = rp + perp * off;
                }
                else if (i < 940)
                {
                    // Carpet the previously bare right hillside facing the player!
                    float hx = Mathf.Lerp(-16f, 16f, (float)rng.NextDouble());
                    float hz = Mathf.Lerp(-26f, -3f, (float)rng.NextDouble());
                    p = new Vector2(hx, hz);
                }
                else
                {
                    p = new Vector2((float)(rng.NextDouble() * 88.0 - 44.0), (float)(rng.NextDouble() * 88.0 - 44.0));
                }
                if (Mathf.Abs(p.x) > 47f || Mathf.Abs(p.y) > 47f) continue;
                if (IsInsideBuildingFootprint(p)) continue;
                if (DistanceToPolyline(p, RoadWaypoints) < 1.85f && rng.NextDouble() > 0.06) continue;

                string vname = PickAvailable(rng, foliageNames);
                if (vname == null) break;
                float sc = Mathf.Lerp(0.82f, 1.42f, (float)rng.NextDouble());
                if (vname == "Foliage_GrassA" || vname == "Foliage_GrassB") sc *= 2.3f;
                else if (vname == "Foliage_BroadleafNettle") sc *= 3.2f;
                else if (vname == "Foliage_ShrubA") sc *= 2.5f;
                else if (vname == "Foliage_ShrubC") sc *= 2.8f;
                else if (vname == "Foliage_ShrubD") sc *= 2.6f;
                else if (vname == "Foliage_RoadWeed") sc *= 2.8f;
                else if (vname == "Foliage_MossCluster") sc *= 4.2f;
                PlaceGrounded(vname, p.x, p.y, (float)(rng.NextDouble() * 360.0), sc, terrain, foliageRoot, -0.02f);
                placedVeg++;
            }

            // 6. 36 Large Overlapping Storm-Flooded Rainwater Pools along Road, Apron, SUV & Courtyard
            Vector3[] puddleCoords =
            {
                // Spawn & lower road (every ~2.5-3m with overlapping shoulder sheets)
                new Vector3(-40.0f, 0f, -40.2f),
                new Vector3(-37.8f, 0f, -37.2f),
                new Vector3(-35.6f, 0f, -35.8f),
                new Vector3(-33.4f, 0f, -33.0f),
                new Vector3(-31.2f, 0f, -31.8f),
                new Vector3(-29.0f, 0f, -28.6f),
                new Vector3(-26.8f, 0f, -27.2f),
                new Vector3(-24.6f, 0f, -24.5f),
                new Vector3(-22.8f, 0f, -23.8f),
                new Vector3(-20.8f, 0f, -21.2f),
                new Vector3(-19.0f, 0f, -19.8f),
                new Vector3(-17.0f, 0f, -17.4f),
                new Vector3(-15.2f, 0f, -16.0f),
                new Vector3(-13.4f, 0f, -13.8f),
                new Vector3(-11.8f, 0f, -12.6f),
                // Shoulders & wheel-rut sheets
                new Vector3(-27.8f, 0f, -26.0f),
                new Vector3(-21.6f, 0f, -23.8f),
                new Vector3(-16.2f, 0f, -15.2f),
                new Vector3(-12.5f, 0f, -14.8f),
                // Checkpoint boom-gate apron
                new Vector3(-9.5f, 0f, -9.5f),
                new Vector3(-7.2f, 0f, -7.2f),
                new Vector3(-5.2f, 0f, -5.0f),
                new Vector3(-3.4f, 0f, -2.6f),
                // Around & beneath Abandoned SUV tires
                new Vector3(-2.2f, 0f, 1.5f),
                new Vector3(-0.8f, 0f, 2.4f),
                new Vector3(0.8f, 0f, 3.4f),
                new Vector3(-1.4f, 0f, -0.4f),
                new Vector3(1.8f, 0f, 1.8f),
                new Vector3(3.2f, 0f, 4.2f),
                // Flooded Research Facility courtyard mirror sheets reflecting the 4 vertical canopy light columns!
                new Vector3(5.5f, 0f, 6.5f),
                new Vector3(8.5f, 0f, 8.8f),
                new Vector3(11.5f, 0f, 10.5f),
                new Vector3(14.2f, 0f, 11.8f),
                new Vector3(7.0f, 0f, 12.2f),
                new Vector3(12.5f, 0f, 7.5f),
                new Vector3(9.8f, 0f, 6.2f),
            };
            Vector3 tPos = terrainGo.transform.position;
            Vector3 tSize = terrain.terrainData.size;
            var placedPuddleBounds = new List<Bounds>();
            for (int i = 0; i < puddleCoords.Length; i++)
            {
                var pc = puddleCoords[i];
                if (IsInsideBuildingFootprint(new Vector2(pc.x, pc.z))) continue;
                float py = terrain.SampleHeight(pc) + 0.032f;
                float nx = Mathf.Clamp01((pc.x - tPos.x) / tSize.x);
                float nz = Mathf.Clamp01((pc.z - tPos.z) / tSize.z);
                Vector3 nrm = terrain.terrainData.GetInterpolatedNormal(nx, nz);
                var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
                q.name = $"WetPuddle_{i}";
                q.transform.SetParent(fxRoot, false);
                q.transform.position = new Vector3(pc.x, py, pc.z);
                q.transform.rotation = Quaternion.FromToRotation(Vector3.up, nrm) * Quaternion.Euler(90f, (float)(rng.NextDouble() * 360.0), 0f);
                q.transform.localScale = new Vector3(Mathf.Lerp(2.6f, 4.2f, (float)rng.NextDouble()), Mathf.Lerp(2.0f, 3.2f, (float)rng.NextDouble()), 1f);
                UnityEngine.Object.DestroyImmediate(q.GetComponent<Collider>());
                var mr = q.GetComponent<MeshRenderer>();
                // Strict non-overlapping transparent puddle bounds check (eliminates transparent sorting flicker & black oval!)
                Bounds qb = mr.bounds;
                qb.Expand(0.15f);
                bool overlaps = false;
                for (int j = 0; j < placedPuddleBounds.Count; j++)
                {
                    if (placedPuddleBounds[j].Intersects(qb)) { overlaps = true; break; }
                }
                if (overlaps)
                {
                    UnityEngine.Object.DestroyImmediate(q);
                    continue;
                }
                placedPuddleBounds.Add(qb);
                mr.sharedMaterial = puddleMat;
                mr.shadowCastingMode = ShadowCastingMode.Off;
            }

            SpawnDecals(decalMats, terrain, fac, booth, decalsRoot, rng);

            CreateReflectionProbe("Probe_Courtyard", new Vector3(10f, 4.5f, 12f), new Vector3(36f, 14f, 36f), fxRoot, 2);
            CreateReflectionProbe("Probe_Checkpoint", new Vector3(-11f, 4.0f, -8f), new Vector3(26f, 12f, 26f), fxRoot, 2);
            CreateReflectionProbe("Probe_ForestSpawn", new Vector3(-28f, 4.5f, -28f), new Vector3(32f, 14f, 32f), fxRoot, 1);

            var lpgGo = new GameObject("LightProbeGroup_Playable");
            lpgGo.transform.SetParent(fxRoot, false);
            var lpg = lpgGo.AddComponent<LightProbeGroup>();
            var probePts = new List<Vector3>();
            for (float gx = -36f; gx <= 28f; gx += 12f)
            {
                for (float gz = -36f; gz <= 28f; gz += 12f)
                {
                    float gy = terrain.SampleHeight(new Vector3(gx, 0f, gz));
                    probePts.Add(new Vector3(gx, gy + 1.2f, gz));
                    probePts.Add(new Vector3(gx, gy + 4.2f, gz));
                }
            }
            lpg.probePositions = probePts.ToArray();

            // Practical storm lights cutting through rain & volumetric fog
            var stormLightsRoot = new GameObject("StormPracticalLights").transform;
            stormLightsRoot.SetParent(fxRoot, false);
            var flickLamps = new List<Light>();

            Vector2[] lampCoords = { new(-24.5f, -21.0f), new(-15.2f, -14.2f), new(1.8f, 12.6f), new(15.2f, 1.8f) };
            for (int li = 0; li < lampCoords.Length; li++)
            {
                float ly = terrain.SampleHeight(new Vector3(lampCoords[li].x, 0f, lampCoords[li].y));
                var lp = CreateStormLight(
                    $"LampLight_{li}", LightType.Point,
                    new Vector3(lampCoords[li].x, ly + 3.25f, lampCoords[li].y),
                    Quaternion.identity, 1500f, 15f, 4800f, Color.white, false, 0, stormLightsRoot, 1.45f);
                if (li == 0 || li == 2) flickLamps.Add(lp);
            }

            // Security Checkpoint cool overcast interior fluorescent + red warning beacon
            Vector3 cpLampPos = booth != null ? B2U(booth.transform, 0f, 0f, 2.65f) : new Vector3(CheckpointCenter.x, cpY + 2.35f, CheckpointCenter.y);
            CreateStormLight(
                "Checkpoint_WarmInterior", LightType.Point,
                cpLampPos,
                Quaternion.identity, 1150f, 9.5f, 4800f, Color.white, false, 0, stormLightsRoot, 0.85f);
            var cpBeacon = CreateStormLight(
                "Checkpoint_RedBeacon", LightType.Point,
                new Vector3(CheckpointCenter.x + 1.2f, cpY + 3.2f, CheckpointCenter.y - 0.8f),
                Quaternion.identity, 520f, 7f, -1f, new Color(1.0f, 0.16f, 0.08f), false, 0, stormLightsRoot, 0.85f);
            flickLamps.Add(cpBeacon);

            // Research Facility entrance floodlights, 4 vertical canopy light columns, interior lobby glow & red emergency light
            // ALL Facility_* lights start OFF (TLOU2-style generator restoration!)
            var facPowerLights = new List<Light>();
            var facPowerIntensities = new List<float>();
            if (fac != null)
            {
                Vector3 fRight = fac.transform.right;
                Vector3 fFwd = fac.transform.forward;
                for (int fi = 0; fi < 2; fi++)
                {
                    float ox = fi == 0 ? -4.8f : 4.8f;
                    Vector3 pos = fac.transform.position + fRight * ox + fFwd * 9.8f + Vector3.up * 6.8f;
                    Vector3 lookTarget = fac.transform.position + fRight * (ox * 0.4f) + fFwd * 13.5f + Vector3.up * 1.4f;
                    var sp = CreateStormLight(
                        $"Facility_FloodSpot_{fi}", LightType.Spot,
                        pos, Quaternion.LookRotation(lookTarget - pos, Vector3.up),
                        11000f, 28f, 5800f, Color.white, true, 1024, stormLightsRoot, 2.1f);
                    sp.spotAngle = 74f;
                    sp.innerSpotAngle = 42f;
                    facPowerLights.Add(sp);
                }
                // 4 recessed cool-white vertical light columns under front entrance canopy (signature misty brutalist shafts!)
                float[] rowXs = { -2.4f, -0.8f, 0.8f, 2.4f };
                for (int ri = 0; ri < rowXs.Length; ri++)
                {
                    var rs = CreateStormLight(
                        $"Facility_RowSpot_{ri}", LightType.Spot,
                        B2U(fac.transform, rowXs[ri], -10.8f, 3.50f),
                        Quaternion.Euler(90f, 0f, 0f),
                        3800f, 10.5f, 5800f, Color.white, false, 0, stormLightsRoot, 4.2f);
                    rs.spotAngle = 44f;
                    rs.innerSpotAngle = 14f;
                    facPowerLights.Add(rs);
                }
                facPowerLights.Add(CreateStormLight(
                    "Facility_EntryCanopyLight", LightType.Point,
                    B2U(fac.transform, 0f, -10.6f, 3.35f),
                    Quaternion.identity, 950f, 10f, 4800f, Color.white, false, 0, stormLightsRoot, 0.85f));
                facPowerLights.Add(CreateStormLight(
                    "Facility_LobbyLight_0", LightType.Point,
                    B2U(fac.transform, -3.5f, -5.8f, 3.55f),
                    Quaternion.identity, 1200f, 12.5f, 4800f, Color.white, false, 0, stormLightsRoot, 0.75f));
                facPowerLights.Add(CreateStormLight(
                    "Facility_LobbyLight_1", LightType.Point,
                    B2U(fac.transform, 4.5f, -5.8f, 3.55f),
                    Quaternion.identity, 1200f, 12.5f, 4800f, Color.white, false, 0, stormLightsRoot, 0.75f));
                facPowerLights.Add(CreateStormLight(
                    "Facility_UpperWindowGlow", LightType.Point,
                    B2U(fac.transform, -6.1f, -6.8f, 7.2f),
                    Quaternion.identity, 600f, 9f, 4200f, Color.white, false, 0, stormLightsRoot, 0.50f));
                var redEmerg = CreateStormLight(
                    "Facility_EmergencyRed", LightType.Point,
                    fac.transform.position + fRight * 10.6f + fFwd * 9.4f + Vector3.up * 3.8f,
                    Quaternion.identity, 850f, 11f, -1f, new Color(1.0f, 0.14f, 0.06f), false, 0, stormLightsRoot, 0.9f);
                facPowerLights.Add(redEmerg);
                flickLamps.Add(redEmerg);

                // Record base intensities and start visibly OFF in both Edit Mode and Play Mode
                foreach (var fl in facPowerLights)
                {
                    facPowerIntensities.Add(fl.intensity);
                    fl.enabled = false;
                }
            }

            if (genGo != null)
            {
                var genCtrl = genGo.AddComponent<FacilityGeneratorController>();
                var gso = new SerializedObject(genCtrl);
                gso.FindProperty("facilityRoot").objectReferenceValue = fac != null ? fac.transform : null;
                gso.FindProperty("electricPanelTransform").objectReferenceValue = panelGo != null ? panelGo.transform : null;
                gso.FindProperty("startPoweredOn").boolValue = false;
                var lArr = gso.FindProperty("facilityLights");
                var iArr = gso.FindProperty("facilityLightBaseIntensities");
                lArr.arraySize = facPowerLights.Count;
                iArr.arraySize = facPowerIntensities.Count;
                for (int i = 0; i < facPowerLights.Count; i++)
                {
                    lArr.GetArrayElementAtIndex(i).objectReferenceValue = facPowerLights[i];
                    iArr.GetArrayElementAtIndex(i).floatValue = facPowerIntensities[i];
                }
                gso.ApplyModifiedPropertiesWithoutUndo();
            }

            var storm = fxRoot.gameObject.AddComponent<StormWeatherController>();
            var so = new SerializedObject(storm);
            so.FindProperty("sunLight").objectReferenceValue = sun;
            so.FindProperty("lightningLight").objectReferenceValue = boltLight;
            so.FindProperty("puddleMaterial").objectReferenceValue = puddleMat;
            so.FindProperty("facilityTransform").objectReferenceValue = fac != null ? fac.transform : null;
            var flickProp = so.FindProperty("flickeringLamps");
            flickProp.arraySize = flickLamps.Count;
            for (int i = 0; i < flickLamps.Count; i++)
                flickProp.GetArrayElementAtIndex(i).objectReferenceValue = flickLamps[i];
            so.ApplyModifiedPropertiesWithoutUndo();

            // Instantiate PROTECTED Stage 1 Player.prefab untouched!
            var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            if (playerPrefab != null)
            {
                float spawnY = terrain.SampleHeight(new Vector3(-34f, 0f, -34f));
                var playerInst = (GameObject)PrefabUtility.InstantiatePrefab(playerPrefab);
                playerInst.transform.position = new Vector3(-34f, spawnY + 0.05f, -34f);
                playerInst.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            }

            // Wire LostTemple AAA Graphics Framework (High/Medium/Low, TAAU DynRes, F3 Perf HUD, F1 Settings Menu)
            LostTemple.Graphics.Editor.GraphicsSetupTool.EnsureGraphicsSystemInCurrentScene();

            EditorSceneManager.SaveScene(scene, ScenePath);
            StaticOcclusionCulling.Compute();
            EditorSceneManager.SaveScene(scene, ScenePath);

            var scenes = EditorBuildSettings.scenes.ToList();
            scenes.RemoveAll(s => s.path == ScenePath);
            scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();

            Debug.Log($"[ForestFacilitySceneBuilder] Saved AAA scene {ScenePath} (trees={placedTrees}, veg={placedVeg}, occlusion=baked).");
        }

        private static Vector2 WorldToLocal2D(Vector2 p, Vector2 center, float yawDeg)
        {
            Vector2 d = p - center;
            float rad = -yawDeg * Mathf.Deg2Rad;
            float cs = Mathf.Cos(rad);
            float sn = Mathf.Sin(rad);
            // Match Unity Quaternion.Euler(0, yaw, 0) local X/Z axes
            return new Vector2(d.x * cs + d.y * sn, -d.x * sn + d.y * cs);
        }

        private static bool IsInsideFacilityOBB(Vector2 p, float pad)
        {
            Vector2 l = WorldToLocal2D(p, FacilityCenter, 225f);
            if (Mathf.Abs(l.x) < 14.2f + pad && l.y > -10.0f - pad && l.y < 13.8f + pad) return true;
            // Exterior right-side staircase wing (in Unity local X negative vs positive side after Blender export)
            if (Mathf.Abs(l.x) > 10.5f && Mathf.Abs(l.x) < 16.0f + pad && l.y > -3.0f - pad && l.y < 12.2f + pad) return true;
            return false;
        }

        private static bool IsInsideCheckpointOBB(Vector2 p, float pad)
        {
            Vector2 l = WorldToLocal2D(p, CheckpointCenter, 225f);
            return l.x > -3.6f - pad && l.x < 8.4f + pad && Mathf.Abs(l.y) < 2.6f + pad;
        }

        private static bool IsInsideBuildingFootprint(Vector2 p)
        {
            return IsInsideFacilityOBB(p, 0.5f) || IsInsideCheckpointOBB(p, 0.5f);
        }

        private static bool IsInsideReservedClearZone(Vector2 p, float roadPad, float cpPad, float ctPad)
        {
            if (IsInsideFacilityOBB(p, 1.5f) || IsInsideCheckpointOBB(p, 1.5f)) return true;
            if (DistanceToPolyline(p, RoadWaypoints) < roadPad) return true;
            if (Vector2.Distance(p, CheckpointCenter) < cpPad) return true;
            if (Vector2.Distance(p, CourtyardCenter) < ctPad) return true;
            if (Vector2.Distance(p, new Vector2(-34f, -34f)) < 8.0f) return true;
            return false;
        }

        private static float SampleMinFootprintHeight(Terrain terrain, float x, float z, float radius)
        {
            // 25-point multi-ring sampling under the entire root flare (center + 3 compass rings)
            float minY = terrain.SampleHeight(new Vector3(x, 0f, z));
            if (radius <= 0.01f) return minY;
            float[] rings = { radius * 0.5f, radius, radius * 1.35f };
            for (int ri = 0; ri < rings.Length; ri++)
            {
                float r = rings[ri];
                for (int i = 0; i < 8; i++)
                {
                    float ang = i * (Mathf.PI * 0.25f);
                    float hy = terrain.SampleHeight(new Vector3(x + Mathf.Cos(ang) * r, 0f, z + Mathf.Sin(ang) * r));
                    if (hy < minY) minY = hy;
                }
            }
            return minY;
        }

        private static GameObject PlaceGrounded(string prefabName, float x, float z, float yaw, float scale, Terrain terrain, Transform parent, float yOffset = 0f, float footprintRadius = 0.5f)
        {
            float y = SampleMinFootprintHeight(terrain, x, z, footprintRadius) + yOffset;
            return SpawnPrefab(prefabName, new Vector3(x, y, z), Quaternion.Euler(0f, yaw, 0f), Vector3.one * scale, parent);
        }

        private static GameObject SpawnPrefab(string prefabName, Vector3 pos, Quaternion rot, Vector3 scale, Transform parent)
        {
            if (!PrefabCache.TryGetValue(prefabName, out var pf) || pf == null) return null;
            var go = (GameObject)PrefabUtility.InstantiatePrefab(pf, parent);
            go.transform.position = pos;
            go.transform.rotation = rot;
            go.transform.localScale = scale;
            return go;
        }

        private static void SpawnDecals(List<Material> decalMats, Terrain terrain, GameObject fac, GameObject booth, Transform root, System.Random rng)
        {
            if (decalMats.Count == 0) return;
            var byName = decalMats.ToDictionary(m => m.name, m => m);
            var placedDecals = new List<Bounds>();

            bool CanPlaceDecal(Vector3 pos, Vector3 size)
            {
                var b = new Bounds(pos, size);
                for (int j = 0; j < placedDecals.Count; j++)
                    if (placedDecals[j].Intersects(b)) return false;
                placedDecals.Add(b);
                return true;
            }

            string[] roadDecals = { "Decal_AsphaltCrack", "Decal_TireTracks", "Decal_Footprints", "Decal_OilStain", "Decal_Grime" };
            for (int i = 0; i < 24; i++)
            {
                float t = i / 23f;
                int seg = Mathf.Clamp((int)(t * (RoadWaypoints.Length - 1)), 0, RoadWaypoints.Length - 2);
                float lt = t * (RoadWaypoints.Length - 1) - seg;
                Vector2 wp = Vector2.Lerp(RoadWaypoints[seg], RoadWaypoints[seg + 1], lt);
                wp += new Vector2((float)(rng.NextDouble() * 1.4 - 0.7), (float)(rng.NextDouble() * 1.4 - 0.7));
                string dname = roadDecals[rng.Next(roadDecals.Length)];
                if (!byName.TryGetValue(dname, out var m)) continue;
                float y = terrain.SampleHeight(new Vector3(wp.x, 0f, wp.y));
                Vector3 dPos = new Vector3(wp.x, y + 0.08f, wp.y);
                Vector3 dSize = dname == "Decal_TireTracks" ? new Vector3(2.4f, 3.6f, 0.35f) : new Vector3(2.0f, 2.0f, 0.35f);
                if (!CanPlaceDecal(dPos, new Vector3(dSize.x, dSize.z, dSize.y))) continue;
                var d = new GameObject($"Decal_{dname}_{i}");
                d.transform.SetParent(root, false);
                d.transform.position = dPos;
                d.transform.rotation = Quaternion.Euler(90f, dname == "Decal_TireTracks" ? 45f : (float)(rng.NextDouble() * 360.0), 0f);
                var dp = d.AddComponent<DecalProjector>();
                dp.material = m;
                dp.size = dSize;
                dp.fadeFactor = 0.82f;
            }

            if (fac != null)
            {
                // Non-overlapping thin-depth wall weathering decals strictly on solid concrete upper/side piers
                string[] wallDecals = { "Decal_RainStreak", "Decal_RustDrip", "Decal_WallMoss", "Decal_ConcreteCrack", "Decal_SpalledConcrete" };
                Vector3 right = fac.transform.right;
                Vector3 front = fac.transform.forward;
                float[] xs = { -10.8f, -6.2f, -2.0f, 2.0f, 6.2f, 10.8f };
                for (int i = 0; i < xs.Length; i++)
                {
                    string dname = wallDecals[i % wallDecals.Length];
                    if (!byName.TryGetValue(dname, out var m)) continue;
                    Vector3 dPos = fac.transform.position + right * xs[i] + front * 9.04f + Vector3.up * 4.55f;
                    Vector3 dSize = new Vector3(2.0f, 2.4f, 0.35f);
                    if (!CanPlaceDecal(dPos, dSize)) continue;
                    var d = new GameObject($"WallDecal_{dname}_{i}");
                    d.transform.SetParent(root, false);
                    d.transform.position = dPos;
                    d.transform.rotation = Quaternion.LookRotation(-front, Vector3.up);
                    var dp = d.AddComponent<DecalProjector>();
                    dp.material = m;
                    dp.size = dSize;
                    dp.fadeFactor = 0.70f;
                }
            }
        }

        private static void CreateReflectionProbe(string name, Vector3 pos, Vector3 boxSize, Transform parent, int importance = 1)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            var rp = go.AddComponent<ReflectionProbe>();
            rp.mode = ReflectionProbeMode.Realtime;
            rp.refreshMode = ReflectionProbeRefreshMode.OnAwake;
            rp.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            rp.resolution = 256;
            rp.size = boxSize;
            rp.importance = importance;
            rp.boxProjection = true;
            var hdRp = go.AddComponent<HDAdditionalReflectionData>();
            hdRp.mode = ProbeSettings.Mode.Realtime;
            hdRp.realtimeMode = ProbeSettings.RealtimeMode.OnEnable;
            hdRp.importance = importance;
            rp.importance = importance;
            hdRp.influenceVolume.boxBlendDistancePositive = Vector3.one * 3.5f;
            hdRp.influenceVolume.boxBlendDistanceNegative = Vector3.one * 3.5f;
        }

        private static Light CreateStormLight(
            string name, LightType type, Vector3 pos, Quaternion rot,
            float lumens, float range, float colorTemp, Color color,
            bool shadows, int shadowRes, Transform parent, float volumetricDimmer = 1.0f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.rotation = rot;
            var l = go.AddComponent<Light>();
            l.type = type;
            l.lightUnit = LightUnit.Lumen;
            l.intensity = lumens;
            l.range = range;
            if (colorTemp > 0f)
            {
                l.useColorTemperature = true;
                l.colorTemperature = colorTemp;
                l.color = Color.white;
            }
            else
            {
                l.useColorTemperature = false;
                l.color = color;
            }
            l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            var hd = go.AddComponent<HDAdditionalLightData>();
            hd.affectsVolumetric = true;
            hd.volumetricDimmer = volumetricDimmer;
            if (shadows)
            {
                hd.EnableShadows(true);
                hd.SetShadowResolution(shadowRes > 0 ? shadowRes : 1024);
                hd.slopeBias = 0.65f;
                hd.normalBias = 0.85f;
                hd.useContactShadow.useOverride = true;
                hd.useContactShadow.@override = true;
            }
            return l;
        }

        private static T AddVolumeComp<T>(VolumeProfile profile) where T : VolumeComponent
        {
            var c = profile.Add<T>(true);
            AssetDatabase.AddObjectToAsset(c, profile);
            return c;
        }

        private static VolumeProfile CreateVolumeProfile()
        {
            // Delete & recreate so all VolumeComponent sub-assets serialize cleanly (prevents empty COMPS=0 profile!)
            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath) != null)
                AssetDatabase.DeleteAsset(VolumeProfilePath);

            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, VolumeProfilePath);

            var visualEnv = AddVolumeComp<VisualEnvironment>(profile);
            visualEnv.skyType.Override((int)SkyType.PhysicallyBased);
            visualEnv.cloudType.Override((int)CloudType.CloudLayer);
            visualEnv.skyAmbientMode.Override(SkyAmbientMode.Dynamic);
            visualEnv.windSpeed.Override(85f);
            visualEnv.windOrientation.Override(55f);

            var sky = AddVolumeComp<PhysicallyBasedSky>(profile);
            sky.active = true;
            sky.airTint.Override(new Color(0.46f, 0.58f, 0.65f));
            sky.aerosolDensity.Override(0.85f);
            sky.aerosolTint.Override(new Color(0.50f, 0.58f, 0.63f));
            sky.colorSaturation.Override(0.35f);

            var cloudLayer = AddVolumeComp<CloudLayer>(profile);
            cloudLayer.opacity.Override(0.98f);
            cloudLayer.layerA.tint.Override(new Color(0.68f, 0.75f, 0.79f));
            cloudLayer.layerA.exposure.Override(1.15f);

            var clouds = AddVolumeComp<VolumetricClouds>(profile);
            clouds.enable.Override(true);
            clouds.cloudPreset = VolumetricClouds.CloudPresets.Stormy;
            clouds.sunLightDimmer.Override(0.32f);
            clouds.ambientLightProbeDimmer.Override(1.45f);
            clouds.numPrimarySteps.Override(32);

            if (_foliageProfile != null)
            {
                var dpl = AddVolumeComp<DiffusionProfileList>(profile);
                dpl.diffusionProfiles.Override(new[] { _foliageProfile });
            }

            var fog = AddVolumeComp<Fog>(profile);
            fog.enabled.Override(true);
            fog.enableVolumetricFog.Override(true);
            fog.meanFreePath.Override(21f);
            fog.maximumHeight.Override(52f);
            fog.albedo.Override(new Color(0.64f, 0.72f, 0.76f));
            fog.anisotropy.Override(0.42f);

            var ao = AddVolumeComp<ScreenSpaceAmbientOcclusion>(profile);
            ao.intensity.Override(1.30f);
            ao.radius.Override(0.85f);
            ao.quality.Override(2);

            var shadows = AddVolumeComp<HDShadowSettings>(profile);
            shadows.maxShadowDistance.Override(75f);

            var contact = AddVolumeComp<ContactShadows>(profile);
            contact.enable.Override(true);
            contact.length.Override(0.22f);

            var ssr = AddVolumeComp<ScreenSpaceReflection>(profile);
            ssr.enabled.Override(true);
            ssr.enabledTransparent.Override(true);
            ssr.minSmoothness = 0.28f;

            var tone = AddVolumeComp<Tonemapping>(profile);
            tone.mode.Override(TonemappingMode.ACES);

            var grade = AddVolumeComp<ColorAdjustments>(profile);
            grade.contrast.Override(8f);
            grade.saturation.Override(-42f);
            grade.colorFilter.Override(new Color(0.88f, 0.94f, 0.97f));

            var split = AddVolumeComp<SplitToning>(profile);
            split.shadows.Override(new Color(0.16f, 0.24f, 0.30f));
            split.highlights.Override(new Color(0.80f, 0.88f, 0.92f));
            split.balance.Override(-16f);

            var vig = AddVolumeComp<Vignette>(profile);
            vig.intensity.Override(0.26f);
            vig.smoothness.Override(0.48f);

            var bloom = AddVolumeComp<Bloom>(profile);
            bloom.threshold.Override(1.15f);
            bloom.intensity.Override(0.24f);

            var exp = AddVolumeComp<Exposure>(profile);
            exp.mode.Override(ExposureMode.Automatic);
            exp.limitMin.Override(-1.0f);
            exp.limitMax.Override(10f);
            exp.compensation.Override(0.55f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }
    }
}
