using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Graphics.Editor
{
    /// <summary>
    /// One-click Editor setup for the Lost Temple AAA Graphics Engineering framework (RTX 5050 8GB, 1080p, 60 FPS).
    /// Creates High / Medium / Low profile assets, enables TAAU Dynamic Resolution (70-100%) on HDRP Assets,
    /// activates 2048 MB Texture Streaming, and wires LostTemple_GraphicsSystem into ForestResearchFacility.
    /// </summary>
    public static class GraphicsSetupTool
    {
        private const string ProfileDir = "Assets/LostTemple/Graphics/Data/QualityProfiles";
        private const string RuntimeMatDir = "Assets/Resources/LostTemple_RuntimeMats";
        private static readonly string[] HdrpAssetsToConfigure =
        {
            "Assets/SampleSceneAssets/Settings/QualityLevels/3HDRPHighFidelity.asset",
            "Assets/SampleSceneAssets/Settings/QualityLevels/2HDRPBalanced.asset",
            "Assets/SampleSceneAssets/Settings/QualityLevels/1HDRPPerformant.asset"
        };

        [MenuItem("LostTemple/Graphics/Setup AAA Graphics System")]
        public static void SetupAll()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("[GraphicsSetupTool] Stop Play Mode before running setup.");
                return;
            }

            Directory.CreateDirectory(ProfileDir);

            // 1. Create / update 3 quality profile assets
            var high = CreateOrUpdateProfile(
                $"{ProfileDir}/Profile_High_RTX5050.asset",
                "High (RTX 5050)", GraphicsPresetTier.High, 2,
                mipLimit: 0, budgetMB: 2048, AnisotropicFiltering.ForceEnable,
                dirRes: 2048, locRes: 1024, shadDist: 60f,
                volFog: true, fogScale: 1.0f, volClouds: true, cloudSteps: 24,
                ao: true, aoQual: 1, ssr: true, ssrTrans: true, contact: true,
                vegDensity: 1.0f, folCull: 52f, lodBias: 0.85f,
                dynRes: true, minScale: 70f, maxScale: 100f, targetScale: 100f);

            var med = CreateOrUpdateProfile(
                $"{ProfileDir}/Profile_Medium.asset",
                "Medium", GraphicsPresetTier.Medium, 3,
                mipLimit: 0, budgetMB: 1536, AnisotropicFiltering.Enable,
                dirRes: 2048, locRes: 1024, shadDist: 48f,
                volFog: true, fogScale: 1.25f, volClouds: true, cloudSteps: 16,
                ao: true, aoQual: 0, ssr: true, ssrTrans: false, contact: true,
                vegDensity: 0.68f, folCull: 38f, lodBias: 0.70f,
                dynRes: true, minScale: 70f, maxScale: 100f, targetScale: 100f);

            var low = CreateOrUpdateProfile(
                $"{ProfileDir}/Profile_Low.asset",
                "Low", GraphicsPresetTier.Low, 4,
                mipLimit: 1, budgetMB: 1024, AnisotropicFiltering.Disable,
                dirRes: 1024, locRes: 512, shadDist: 35f,
                volFog: false, fogScale: 1.6f, volClouds: false, cloudSteps: 0,
                ao: false, aoQual: 0, ssr: false, ssrTrans: false, contact: false,
                vegDensity: 0.38f, folCull: 25f, lodBias: 0.55f,
                dynRes: true, minScale: 70f, maxScale: 100f, targetScale: 85f);

            // 2. Enable Software TAAU Dynamic Resolution (70%-100%) on the 3 target HDRP Assets
            foreach (var assetPath in HdrpAssetsToConfigure)
            {
                ConfigureHdrpDynamicRes(assetPath);
            }

            // 3. Enable Texture Streaming in Project Quality Settings (8 GB VRAM protection)
            QualitySettings.streamingMipmapsActive = true;
            QualitySettings.streamingMipmapsMemoryBudget = 2048;
            QualitySettings.streamingMipmapsMaxLevelReduction = 2;
            QualitySettings.streamingMipmapsAddAllCameras = true;

            // 4. Create serialized HDRP/Unlit template materials in Resources so Standalone builds keep their variants
            CreateRuntimeUnlitTemplates();

            // 5. Optimize forest tree LOD thresholds & remove expensive undergrowth shadow casters
            OptimizeForestLodAndShadowsInCurrentScene();

            // 6. Wire LostTemple_GraphicsSystem in currently open scene & save
            EnsureGraphicsSystemInCurrentScene(high, med, low);
            AssetDatabase.SaveAssets();
            Debug.Log("[GraphicsSetupTool] AAA Graphics System setup completed (High/Medium/Low, GRD Disabled, TAAU DynRes 70-100%, Texture Streaming 2048 MB, Forest LOD/Shadow optimized, HDRP/Unlit templates).");
        }

        [MenuItem("LostTemple/Graphics/Optimize Forest LOD & Shadows")]
        public static void OptimizeForestLodAndShadowsInCurrentScene()
        {
            int treeLodsUpdated = 0;
            int treeL2ShadowOff = 0;
            int undergrowthShadowOff = 0;
            int undergrowthLodsUpdated = 0;
            bool sceneModified = false;

            var forestTrees = GameObject.Find("ForestTrees");
            if (forestTrees != null)
            {
                var groups = forestTrees.GetComponentsInChildren<LODGroup>(true);
                foreach (var lg in groups)
                {
                    if (lg == null) continue;
                    var lods = lg.GetLODs();
                    if (lods.Length >= 3)
                    {
                        lods[0].screenRelativeTransitionHeight = 0.52f;
                        lods[1].screenRelativeTransitionHeight = 0.24f;
                        lods[2].screenRelativeTransitionHeight = 0.025f;
                        lg.SetLODs(lods);
                        lg.RecalculateBounds();
                        EditorUtility.SetDirty(lg);
                        treeLodsUpdated++;
                        sceneModified = true;

                        var l2Renderers = lods[2].renderers;
                        if (l2Renderers != null)
                        {
                            foreach (var r in l2Renderers)
                            {
                                if (r != null && r.shadowCastingMode != ShadowCastingMode.Off)
                                {
                                    r.shadowCastingMode = ShadowCastingMode.Off;
                                    EditorUtility.SetDirty(r);
                                    treeL2ShadowOff++;
                                    sceneModified = true;
                                }
                            }
                        }
                    }
                }
            }

            var undergrowth = GameObject.Find("Undergrowth") ?? GameObject.Find("Foliage");
            if (undergrowth != null)
            {
                var renderers = undergrowth.GetComponentsInChildren<MeshRenderer>(true);
                foreach (var r in renderers)
                {
                    if (r != null && r.shadowCastingMode != ShadowCastingMode.Off)
                    {
                        r.shadowCastingMode = ShadowCastingMode.Off;
                        EditorUtility.SetDirty(r);
                        undergrowthShadowOff++;
                        sceneModified = true;
                    }
                }

                var groups = undergrowth.GetComponentsInChildren<LODGroup>(true);
                foreach (var lg in groups)
                {
                    if (lg == null) continue;
                    var lods = lg.GetLODs();
                    if (lods.Length >= 3)
                    {
                        lods[0].screenRelativeTransitionHeight = 0.35f;
                        lods[1].screenRelativeTransitionHeight = 0.16f;
                        lods[2].screenRelativeTransitionHeight = 0.03f;
                        lg.SetLODs(lods);
                        lg.RecalculateBounds();
                        EditorUtility.SetDirty(lg);
                        undergrowthLodsUpdated++;
                        sceneModified = true;
                    }
                }
            }

            if (sceneModified)
            {
                var scene = EditorSceneManager.GetActiveScene();
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }

            Debug.Log($"[GraphicsSetupTool] Forest optimized: treeLODs={treeLodsUpdated}, treeL2ShadowsOff={treeL2ShadowOff}, undergrowthShadowsOff={undergrowthShadowOff}, undergrowthLODs={undergrowthLodsUpdated}");
        }

        [MenuItem("LostTemple/Graphics/Create Runtime Shader Templates")]
        public static void CreateRuntimeUnlitTemplates()
        {
            Shader sh = Shader.Find("HDRP/Unlit");
            if (sh == null)
            {
                Debug.LogError("[GraphicsSetupTool] HDRP/Unlit shader not found.");
                return;
            }

            Directory.CreateDirectory(RuntimeMatDir);

            CreateOrUpdateUnlitTemplate($"{RuntimeMatDir}/Mat_HDRPUnlit_Opaque.mat", sh, transparent: false, additive: false);
            CreateOrUpdateUnlitTemplate($"{RuntimeMatDir}/Mat_HDRPUnlit_TransAlpha.mat", sh, transparent: true, additive: false);
            CreateOrUpdateUnlitTemplate($"{RuntimeMatDir}/Mat_HDRPUnlit_TransAdd.mat", sh, transparent: true, additive: true);

            Shader rippleSh = Shader.Find("Hidden/LostTemple/RainRippleNormalGen");
            if (rippleSh != null)
            {
                string rippleMatPath = $"{RuntimeMatDir}/Mat_RainRippleGen.mat";
                var rMat = AssetDatabase.LoadAssetAtPath<Material>(rippleMatPath);
                if (rMat == null)
                {
                    rMat = new Material(rippleSh);
                    AssetDatabase.CreateAsset(rMat, rippleMatPath);
                }
                else if (rMat.shader != rippleSh)
                {
                    rMat.shader = rippleSh;
                }
                EditorUtility.SetDirty(rMat);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[GraphicsSetupTool] Created/updated runtime shader template materials in {RuntimeMatDir}");
        }

        private static Material CreateOrUpdateUnlitTemplate(string path, Shader sh, bool transparent, bool additive)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(sh);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != sh)
            {
                mat.shader = sh;
            }

            if (mat.HasProperty("_UnlitColor"))
                mat.SetColor("_UnlitColor", Color.white);
            if (mat.HasProperty("_AlphaCutoffEnable"))
                mat.SetFloat("_AlphaCutoffEnable", 0f);
            if (mat.HasProperty("_DoubleSidedEnable"))
                mat.SetFloat("_DoubleSidedEnable", transparent ? 1f : 0f);

            if (transparent)
            {
                if (mat.HasProperty("_SurfaceType"))
                    mat.SetFloat("_SurfaceType", 1f);
                if (mat.HasProperty("_BlendMode"))
                    mat.SetFloat("_BlendMode", additive ? 1f : 0f);
                if (mat.HasProperty("_EnableFogOnTransparent"))
                    mat.SetFloat("_EnableFogOnTransparent", 1f);
                if (mat.HasProperty("_ZWrite"))
                    mat.SetFloat("_ZWrite", 0f);
                if (mat.HasProperty("_TransparentZWrite"))
                    mat.SetFloat("_TransparentZWrite", 0f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else
            {
                if (mat.HasProperty("_SurfaceType"))
                    mat.SetFloat("_SurfaceType", 0f);
                if (mat.HasProperty("_BlendMode"))
                    mat.SetFloat("_BlendMode", 0f);
                if (mat.HasProperty("_EnableFogOnTransparent"))
                    mat.SetFloat("_EnableFogOnTransparent", 0f);
                if (mat.HasProperty("_ZWrite"))
                    mat.SetFloat("_ZWrite", 1f);
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }

            HDMaterial.ValidateMaterial(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        public static void EnsureGraphicsSystemInCurrentScene(
            GraphicsQualityProfile high = null,
            GraphicsQualityProfile med = null,
            GraphicsQualityProfile low = null)
        {
            if (high == null) high = AssetDatabase.LoadAssetAtPath<GraphicsQualityProfile>($"{ProfileDir}/Profile_High_RTX5050.asset");
            if (med == null) med = AssetDatabase.LoadAssetAtPath<GraphicsQualityProfile>($"{ProfileDir}/Profile_Medium.asset");
            if (low == null) low = AssetDatabase.LoadAssetAtPath<GraphicsQualityProfile>($"{ProfileDir}/Profile_Low.asset");

            var go = GameObject.Find("LostTemple_GraphicsSystem");
            if (go == null) go = new GameObject("LostTemple_GraphicsSystem");

            var gm = GetOrAdd<GraphicsManager>(go);
            var env = GetOrAdd<HDRPEnvironmentController>(go);
            var veg = GetOrAdd<VegetationDensityController>(go);
            var tex = GetOrAdd<TextureMemoryController>(go);
            var ft = GetOrAdd<FrameTimeMonitor>(go);
            var mem = GetOrAdd<MemoryMonitor>(go);
            var dyn = GetOrAdd<DynamicResolutionController>(go);
            GetOrAdd<PerformanceMonitor>(go);
            GetOrAdd<GraphicsSettingsUI>(go);
            GetOrAdd<LostTemple.Environment.PlayerChestFlashlight>(go);

            var so = new SerializedObject(gm);
            var profProp = so.FindProperty("profiles");
            profProp.arraySize = 3;
            profProp.GetArrayElementAtIndex(0).objectReferenceValue = high;
            profProp.GetArrayElementAtIndex(1).objectReferenceValue = med;
            profProp.GetArrayElementAtIndex(2).objectReferenceValue = low;
            so.FindProperty("defaultProfileIndex").intValue = 0;
            so.FindProperty("environmentController").objectReferenceValue = env;
            so.FindProperty("vegetationController").objectReferenceValue = veg;
            so.FindProperty("textureController").objectReferenceValue = tex;
            so.FindProperty("dynamicResController").objectReferenceValue = dyn;
            so.FindProperty("frameTimeMonitor").objectReferenceValue = ft;
            so.FindProperty("memoryMonitor").objectReferenceValue = mem;
            so.ApplyModifiedPropertiesWithoutUndo();

            var mainCam = Camera.main;
            if (mainCam != null)
            {
                var hdCam = mainCam.GetComponent<HDAdditionalCameraData>();
                if (hdCam != null)
                {
                    hdCam.allowDynamicResolution = true;
                    EditorUtility.SetDirty(hdCam);
                }
            }

            EditorSceneManager.MarkSceneDirty(go.scene);
            EditorSceneManager.SaveScene(go.scene);
        }

        private static void ConfigureHdrpDynamicRes(string assetPath)
        {
            var asset = AssetDatabase.LoadAssetAtPath<HDRenderPipelineAsset>(assetPath);
            if (asset == null) return;

            var so = new SerializedObject(asset);
            bool modified = false;

            var dr = so.FindProperty("m_RenderPipelineSettings.dynamicResolutionSettings");
            if (dr != null)
            {
                var en = dr.FindPropertyRelative("enabled");
                if (en != null) en.boolValue = true;
                var typ = dr.FindPropertyRelative("dynResType");
                if (typ != null) typ.enumValueIndex = (int)DynamicResolutionType.Software;
                var up = dr.FindPropertyRelative("upsampleFilter");
                if (up != null) up.intValue = (int)DynamicResUpscaleFilter.TAAU;
                var minP = dr.FindPropertyRelative("minPercentage");
                if (minP != null) minP.floatValue = 70f;
                var maxP = dr.FindPropertyRelative("maxPercentage");
                if (maxP != null) maxP.floatValue = 100f;
                var force = dr.FindPropertyRelative("forceResolution");
                if (force != null) force.boolValue = false;
                modified = true;
            }
            else
            {
                Debug.LogWarning($"[GraphicsSetupTool] Could not locate dynamicResolutionSettings on {assetPath}");
            }

            // Disable GPU Resident Drawer to prevent DX12 DXGI_ERROR_DEVICE_HUNG (0x887A0006) crashes on RTX 5050 Laptop
            var grdMode = so.FindProperty("m_RenderPipelineSettings.gpuResidentDrawerSettings.mode");
            if (grdMode != null)
            {
                grdMode.enumValueIndex = 0; // Disabled
                modified = true;
            }
            var grdOcc = so.FindProperty("m_RenderPipelineSettings.gpuResidentDrawerSettings.enableOcclusionCullingInCameras");
            if (grdOcc != null)
            {
                grdOcc.boolValue = false;
                modified = true;
            }

            if (modified)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(asset);
                Debug.Log($"[GraphicsSetupTool] Configured TAAU DynRes (70-100%) and disabled GPU Resident Drawer on {assetPath}");
            }
        }

        private static GraphicsQualityProfile CreateOrUpdateProfile(
            string path, string name, GraphicsPresetTier tier, int qIdx,
            int mipLimit, int budgetMB, AnisotropicFiltering aniso,
            int dirRes, int locRes, float shadDist,
            bool volFog, float fogScale, bool volClouds, int cloudSteps,
            bool ao, int aoQual, bool ssr, bool ssrTrans, bool contact,
            float vegDensity, float folCull, float lodBias,
            bool dynRes, float minScale, float maxScale, float targetScale)
        {
            var p = AssetDatabase.LoadAssetAtPath<GraphicsQualityProfile>(path);
            if (p == null)
            {
                p = ScriptableObject.CreateInstance<GraphicsQualityProfile>();
                AssetDatabase.CreateAsset(p, path);
            }

            p.profileName = name;
            p.tier = tier;
            p.unityQualityLevelIndex = qIdx;
            p.globalTextureMipmapLimit = mipLimit;
            p.textureStreamingBudgetMB = budgetMB;
            p.anisotropicFiltering = aniso;
            p.directionalShadowResolution = dirRes;
            p.localShadowResolution = locRes;
            p.shadowDistance = shadDist;
            p.volumetricFogEnabled = volFog;
            p.volumetricFogMeanFreePathScale = fogScale;
            p.volumetricCloudsEnabled = volClouds;
            p.volumetricCloudsPrimarySteps = cloudSteps;
            p.aoEnabled = ao;
            p.aoQuality = aoQual;
            p.ssrEnabled = ssr;
            p.ssrTransparentEnabled = ssrTrans;
            p.contactShadowsEnabled = contact;
            p.vegetationDensity = vegDensity;
            p.foliageCullDistance = folCull;
            p.lodBias = lodBias;
            p.dynamicResolutionEnabled = dynRes;
            p.minRenderScale = minScale;
            p.maxRenderScale = maxScale;
            p.targetRenderScale = targetScale;
            p.antialiasingMode = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            p.motionBlurEnabled = false;
            p.depthOfFieldEnabled = false;

            EditorUtility.SetDirty(p);
            return p;
        }

        private static T GetOrAdd<T>(GameObject go) where T : Component
        {
            var c = go.GetComponent<T>();
            return c != null ? c : go.AddComponent<T>();
        }
    }
}
