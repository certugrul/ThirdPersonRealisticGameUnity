using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Functional in-game PC Graphics Settings overlay (toggle with F1).
    /// Every control applies directly to HDRP, QualitySettings, Dynamic Resolution, and Vegetation at runtime.
    /// </summary>
    [DisallowMultipleComponent]
    public class GraphicsSettingsUI : MonoBehaviour
    {
        public bool IsOpen => _open;

        private bool _open;
        private GraphicsManager _gm;
        private RuntimeGraphicsSettings _draft;
        private List<Resolution> _resolutions = new List<Resolution>();
        private int _resIndex;
        private Vector2 _scroll;
        private CursorLockMode _prevLock;
        private bool _prevCursorVis;

        private Texture2D _bgTex;
        private Texture2D _btnTex;
        private Texture2D _btnActiveTex;
        private GUIStyle _panelStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _btnStyle;
        private GUIStyle _btnActiveStyle;

        private static readonly string[] AaNames = { "Kapalı", "FXAA", "TAA", "SMAA" };
        private static readonly string[] TexNames = { "Yüksek", "Orta", "Düşük" };
        private static readonly int[] FpsOptions = { 60, 90, 120, -1 };

        private void Awake()
        {
            _gm = GetComponent<GraphicsManager>();
            BuildResolutionList();
        }

        private void OnDestroy()
        {
            if (_bgTex != null) Destroy(_bgTex);
            if (_btnTex != null) Destroy(_btnTex);
            if (_btnActiveTex != null) Destroy(_btnActiveTex);
        }

        private void BuildResolutionList()
        {
            _resolutions.Clear();
            var seen = new HashSet<string>();
            foreach (var r in Screen.resolutions)
            {
                if (r.width < 1280 || r.height < 720) continue;
                string key = $"{r.width}x{r.height}";
                if (seen.Add(key)) _resolutions.Add(r);
            }
            if (_resolutions.Count == 0)
                _resolutions.Add(new Resolution { width = 1920, height = 1080 });
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f1Key.wasPressedThisFrame)
                SetOpen(!_open);
        }

        public void SetOpen(bool open)
        {
            if (_open == open) return;
            _open = open;

            if (_open)
            {
                _prevLock = Cursor.lockState;
                _prevCursorVis = Cursor.visible;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                if (_gm != null)
                {
                    _draft = _gm.CurrentSettings;
                    SyncResIndex();
                }
            }
            else
            {
                Cursor.lockState = _prevLock;
                Cursor.visible = _prevCursorVis;
            }
        }

        private void SyncResIndex()
        {
            _resIndex = 0;
            for (int i = 0; i < _resolutions.Count; i++)
            {
                if (_resolutions[i].width == _draft.width && _resolutions[i].height == _draft.height)
                {
                    _resIndex = i;
                    break;
                }
            }
        }

        private void OnGUI()
        {
            if (!_open) return;
            if (_gm == null) _gm = GetComponent<GraphicsManager>();
            if (_gm == null) return;
            if (_resolutions.Count == 0) BuildResolutionList();
            EnsureStyles();

            float w = Mathf.Min(540f, Screen.width - 40f);
            float h = Mathf.Min(640f, Screen.height - 40f);
            float x = (Screen.width - w) * 0.5f;
            float y = (Screen.height - h) * 0.5f;

            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _panelStyle);
            GUI.Label(new Rect(x + 20f, y + 14f, w - 120f, 26f), "GRAFİK AYARLARI  (RTX 5050 • HDRP 17.4)", _titleStyle);
            if (GUI.Button(new Rect(x + w - 88f, y + 14f, 68f, 24f), "Kapat", _btnStyle))
                SetOpen(false);

            Rect viewRect = new Rect(x + 16f, y + 48f, w - 32f, h - 108f);
            Rect contentRect = new Rect(0f, 0f, viewRect.width - 20f, 720f);
            _scroll = GUI.BeginScrollView(viewRect, _scroll, contentRect);

            float cy = 6f;
            float lw = 210f;
            float cw = contentRect.width - lw - 12f;

            // Quality Presets
            GUI.Label(new Rect(4f, cy, lw, 24f), "Kalite Profili:", _labelStyle);
            string[] pLabels = { "Yüksek", "Orta", "Düşük" };
            float bw = (cw - 8f) / 3f;
            for (int i = 0; i < 3; i++)
            {
                bool active = _draft.presetIndex == i;
                if (GUI.Button(new Rect(lw + i * (bw + 4f), cy, bw, 26f), pLabels[i], active ? _btnActiveStyle : _btnStyle))
                {
                    _gm.ApplyProfile(i, false);
                    _draft = _gm.CurrentSettings;
                }
            }
            cy += 36f;

            // Weather Mode Selector
            GUI.Label(new Rect(4f, cy, lw, 24f), "Hava Durumu:", _labelStyle);
            float ww = (cw - 6f) * 0.5f;
            bool isStorm = _draft.weatherMode == 0;
            if (GUI.Button(new Rect(lw, cy, ww, 26f), "Fırtına (Yağmur)", isStorm ? _btnActiveStyle : _btnStyle))
            {
                _gm.SetWeatherMode(0, false);
                _draft.weatherMode = 0;
            }
            if (GUI.Button(new Rect(lw + ww + 6f, cy, ww, 26f), "Güneşli (Gündüz)", !isStorm ? _btnActiveStyle : _btnStyle))
            {
                _gm.SetWeatherMode(1, false);
                _draft.weatherMode = 1;
            }
            cy += 36f;

            // Resolution
            var curRes = _resolutions[Mathf.Clamp(_resIndex, 0, _resolutions.Count - 1)];
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Çözünürlük ({curRes.width}x{curRes.height}):", _labelStyle);
            if (GUI.Button(new Rect(lw, cy, 42f, 24f), "<", _btnStyle))
            {
                _resIndex = (_resIndex - 1 + _resolutions.Count) % _resolutions.Count;
                _draft.width = _resolutions[_resIndex].width;
                _draft.height = _resolutions[_resIndex].height;
            }
            if (GUI.Button(new Rect(lw + 48f, cy, 42f, 24f), ">", _btnStyle))
            {
                _resIndex = (_resIndex + 1) % _resolutions.Count;
                _draft.width = _resolutions[_resIndex].width;
                _draft.height = _resolutions[_resIndex].height;
            }
            bool isFs = _draft.fullScreenMode != FullScreenMode.Windowed;
            if (GUI.Button(new Rect(lw + 100f, cy, cw - 100f, 24f), isFs ? "Tam Ekran" : "Pencere", isFs ? _btnActiveStyle : _btnStyle))
                _draft.fullScreenMode = isFs ? FullScreenMode.Windowed : FullScreenMode.FullScreenWindow;
            cy += 32f;

            // VSync & FPS Limit
            GUI.Label(new Rect(4f, cy, lw, 24f), "VSync / FPS Limiti:", _labelStyle);
            bool vs = _draft.vSyncCount > 0;
            if (GUI.Button(new Rect(lw, cy, 90f, 24f), vs ? "VSync: Açık" : "VSync: Kapalı", vs ? _btnActiveStyle : _btnStyle))
                _draft.vSyncCount = vs ? 0 : 1;
            string fpsLbl = _draft.targetFrameRate < 0 ? "Limitsiz" : $"{_draft.targetFrameRate} FPS";
            if (GUI.Button(new Rect(lw + 98f, cy, cw - 98f, 24f), fpsLbl, _btnStyle))
            {
                int idx = System.Array.IndexOf(FpsOptions, _draft.targetFrameRate);
                _draft.targetFrameRate = FpsOptions[(idx + 1) % FpsOptions.Length];
            }
            cy += 34f;

            // Textures & Aniso
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Doku Kalitesi ({TexNames[_draft.textureMipmapLimit]}):", _labelStyle);
            if (GUI.Button(new Rect(lw, cy, 96f, 24f), "Değiştir", _btnStyle))
                _draft.textureMipmapLimit = (_draft.textureMipmapLimit + 1) % 3;
            if (GUI.Button(new Rect(lw + 104f, cy, cw - 104f, 24f), _draft.anisotropicEnabled ? "Aniso: Açık" : "Aniso: Kapalı", _draft.anisotropicEnabled ? _btnActiveStyle : _btnStyle))
                _draft.anisotropicEnabled = !_draft.anisotropicEnabled;
            cy += 32f;

            // Shadow Quality & Distance
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Gölge Çöz. ({_draft.directionalShadowRes}):", _labelStyle);
            if (GUI.Button(new Rect(lw, cy, cw, 24f), _draft.directionalShadowRes >= 2048 ? "2048 (Yüksek)" : "1024 (Performans)", _draft.directionalShadowRes >= 2048 ? _btnActiveStyle : _btnStyle))
            {
                _draft.directionalShadowRes = _draft.directionalShadowRes >= 2048 ? 1024 : 2048;
                _draft.localShadowRes = _draft.directionalShadowRes >= 2048 ? 1024 : 512;
            }
            cy += 30f;

            GUI.Label(new Rect(4f, cy, lw, 24f), $"Gölge Mesafesi: {_draft.shadowDistance:F0} m", _labelStyle);
            _draft.shadowDistance = GUI.HorizontalSlider(new Rect(lw, cy + 6f, cw, 16f), _draft.shadowDistance, 35f, 95f);
            cy += 32f;

            // Atmosphere & Effects
            _draft.volumetricFog = DrawToggleRow(ref cy, lw, cw, "Volumetric Fog", _draft.volumetricFog);
            _draft.volumetricClouds = DrawToggleRow(ref cy, lw, cw, "Volumetric Clouds", _draft.volumetricClouds);
            _draft.aoEnabled = DrawToggleRow(ref cy, lw, cw, "Ambient Occlusion (SSAO)", _draft.aoEnabled);
            _draft.ssrEnabled = DrawToggleRow(ref cy, lw, cw, "Screen Space Reflections", _draft.ssrEnabled);
            _draft.contactShadowsEnabled = DrawToggleRow(ref cy, lw, cw, "Contact Shadows", _draft.contactShadowsEnabled);

            // AA & Post
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Anti-Aliasing ({AaNames[Mathf.Clamp(_draft.antialiasingMode, 0, 3)]}):", _labelStyle);
            if (GUI.Button(new Rect(lw, cy, cw, 24f), AaNames[Mathf.Clamp(_draft.antialiasingMode, 0, 3)], _btnStyle))
                _draft.antialiasingMode = (_draft.antialiasingMode + 1) % 4;
            cy += 32f;

            _draft.motionBlur = DrawToggleRow(ref cy, lw, cw, "Motion Blur", _draft.motionBlur);
            _draft.depthOfField = DrawToggleRow(ref cy, lw, cw, "Depth of Field", _draft.depthOfField);

            // Vegetation & LOD
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Bitki Yoğunluğu: {_draft.vegetationDensity * 100f:F0}%", _labelStyle);
            _draft.vegetationDensity = GUI.HorizontalSlider(new Rect(lw, cy + 6f, cw, 16f), _draft.vegetationDensity, 0.30f, 1.0f);
            cy += 30f;

            GUI.Label(new Rect(4f, cy, lw, 24f), $"LOD Kalitesi: {_draft.lodBias:F2}", _labelStyle);
            _draft.lodBias = GUI.HorizontalSlider(new Rect(lw, cy + 6f, cw, 16f), _draft.lodBias, 0.50f, 1.50f);
            cy += 32f;

            // Dynamic Resolution & Render Scale
            _draft.dynamicResolution = DrawToggleRow(ref cy, lw, cw, "Dinamik Çözünürlük (TAAU)", _draft.dynamicResolution);
            GUI.Label(new Rect(4f, cy, lw, 24f), $"Render Ölçeği: {_draft.renderScalePercent:F0}%", _labelStyle);
            _draft.renderScalePercent = GUI.HorizontalSlider(new Rect(lw, cy + 6f, cw, 16f), _draft.renderScalePercent, 70f, 100f);

            GUI.EndScrollView();

            // Footer buttons
            float fy = y + h - 46f;
            if (GUI.Button(new Rect(x + 20f, fy, 170f, 32f), "Uygula & Kaydet", _btnActiveStyle))
                _gm.ApplyRuntimeSettings(_draft, true);
            if (GUI.Button(new Rect(x + 200f, fy, 170f, 32f), "Varsayılana Sıfırla", _btnStyle))
            {
                _gm.RestoreDefaults();
                _draft = _gm.CurrentSettings;
            }
            if (GUI.Button(new Rect(x + w - 130f, fy, 110f, 32f), "Kapat (F1)", _btnStyle))
                SetOpen(false);
        }

        private bool DrawToggleRow(ref float cy, float lw, float cw, string label, bool val)
        {
            GUI.Label(new Rect(4f, cy, lw, 24f), label + ":", _labelStyle);
            if (GUI.Button(new Rect(lw, cy, cw, 24f), val ? "Açık" : "Kapalı", val ? _btnActiveStyle : _btnStyle))
                val = !val;
            cy += 30f;
            return val;
        }

        private void EnsureStyles()
        {
            if (_panelStyle != null) return;
            _bgTex = MakeTex(new Color(0.05f, 0.07f, 0.09f, 0.92f));
            _btnTex = MakeTex(new Color(0.14f, 0.18f, 0.22f, 0.95f));
            _btnActiveTex = MakeTex(new Color(0.18f, 0.46f, 0.34f, 0.98f));

            _panelStyle = new GUIStyle(GUI.skin.box) { normal = { background = _bgTex } };
            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.76f, 0.96f, 0.84f) }
            };
            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                alignment = TextAnchor.MiddleLeft,
                normal = { textColor = new Color(0.90f, 0.94f, 0.96f) }
            };
            _btnStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                normal = { background = _btnTex, textColor = new Color(0.88f, 0.92f, 0.94f) },
                hover = { background = _btnTex, textColor = Color.white }
            };
            _btnActiveStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { background = _btnActiveTex, textColor = Color.white },
                hover = { background = _btnActiveTex, textColor = Color.white }
            };
        }

        private static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1);
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }
    }
}
