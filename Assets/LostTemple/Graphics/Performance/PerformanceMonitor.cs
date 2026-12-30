using UnityEngine;
using UnityEngine.InputSystem;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Toggleable F3 performance diagnostics HUD and benchmark snapshot helper.
    /// Zero allocations when hidden.
    /// </summary>
    [DisallowMultipleComponent]
    public class PerformanceMonitor : MonoBehaviour
    {
        [SerializeField] private bool showOnStart = false;

        public bool IsVisible => _visible;

        private bool _visible;
        private FrameTimeMonitor _ft;
        private MemoryMonitor _mem;
        private DynamicResolutionController _dyn;
        private GraphicsManager _gm;

        private Texture2D _bgTex;
        private GUIStyle _boxStyle;
        private GUIStyle _textStyle;
        private GUIStyle _headerStyle;

        private void Awake()
        {
            _visible = showOnStart;
            _ft = GetComponent<FrameTimeMonitor>();
            _mem = GetComponent<MemoryMonitor>();
            _dyn = GetComponent<DynamicResolutionController>();
            _gm = GetComponent<GraphicsManager>();
        }

        private void OnDestroy()
        {
            if (_bgTex != null) Destroy(_bgTex);
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f3Key.wasPressedThisFrame)
                _visible = !_visible;
        }

        public void SetVisible(bool visible) => _visible = visible;

        public string CaptureBenchmarkSnapshot(string label)
        {
            string profile = _gm != null && _gm.ActiveProfile != null ? _gm.ActiveProfile.profileName : "N/A";
            float fps = _ft != null ? _ft.CurrentFps : 0f;
            float avg = _ft != null ? _ft.AverageFps : 0f;
            float low1 = _ft != null ? _ft.OnePercentLowFps : 0f;
            float ftMs = _ft != null ? _ft.FrameTimeMs : 0f;
            string gpu = _ft != null && _ft.HasValidGpuTiming ? $"{_ft.GpuFrameTimeMs:F2} ms" : "N/A";
            float cpu = _ft != null ? _ft.CpuFrameTimeMs : 0f;
            long dc = _ft != null ? _ft.DrawCalls : 0;
            long sp = _ft != null ? _ft.SetPassCalls : 0;
            long tris = _ft != null ? _ft.Triangles : 0;
            float tex = _mem != null ? _mem.CurrentTextureMB : 0f;
            float vram = _mem != null ? _mem.TotalVramMB : 0f;
            float rs = _dyn != null ? _dyn.CurrentScalePercent : 100f;
            string rsMode = _dyn != null && _dyn.IsGpuTimedActive ? "AUTO" : "MANUAL";

            return $"[BENCH:{label}] Profile={profile} | FPS={fps:F1} Avg={avg:F1} 1%Low={low1:F1} | Frame={ftMs:F2}ms GPU={gpu} CPU={cpu:F2}ms | DC={dc} SetPass={sp} Tris={tris:N0} | Scale={rs:F0}%({rsMode}) | Tex={tex:F0}MB VRAM={vram:F0}MB";
        }

        private void OnGUI()
        {
            if (!_visible) return;
            EnsureStyles();

            const float w = 365f;
            const float h = 238f;
            Rect panel = new Rect(14f, 14f, w, h);
            GUI.Box(panel, GUIContent.none, _boxStyle);

            float y = 22f;
            GUI.Label(new Rect(24f, y, w - 20f, 20f), "LOST TEMPLE — PERF (F3)", _headerStyle); y += 22f;

            string profile = _gm != null && _gm.ActiveProfile != null ? _gm.ActiveProfile.profileName : "Default";
            GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Profil: {profile}  |  {Screen.width}x{Screen.height}", _textStyle); y += 18f;
            GUI.Label(new Rect(24f, y, w - 20f, 18f), $"{SystemInfo.graphicsDeviceName}", _textStyle); y += 20f;

            if (_ft != null)
            {
                Color old = GUI.contentColor;
                GUI.contentColor = _ft.AverageFps >= 58f ? new Color(0.45f, 1f, 0.58f) : (_ft.AverageFps >= 40f ? new Color(1f, 0.85f, 0.35f) : new Color(1f, 0.42f, 0.38f));
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"FPS: {_ft.CurrentFps:F1}   Ort: {_ft.AverageFps:F1}   1% Alt: {_ft.OnePercentLowFps:F1}", _textStyle); y += 18f;
                GUI.contentColor = old;

                string gpuStr = _ft.HasValidGpuTiming ? $"{_ft.GpuFrameTimeMs:F2} ms" : "N/A (Editor)";
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Kare: {_ft.FrameTimeMs:F2} ms  |  GPU: {gpuStr}", _textStyle); y += 18f;
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"CPU Main: {_ft.CpuFrameTimeMs:F2} ms", _textStyle); y += 18f;
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Draw Calls: {_ft.DrawCalls}   SetPass: {_ft.SetPassCalls}", _textStyle); y += 18f;
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Tris: {_ft.Triangles:N0}   Verts: {_ft.Vertices:N0}", _textStyle); y += 18f;
            }

            if (_dyn != null)
            {
                string mode = _dyn.IsGpuTimedActive ? "TAAU AUTO" : (_dyn.IsAutoEnabled ? "TAAU (Manuel Fallback)" : "Manuel");
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Çöz. Ölçeği: {_dyn.CurrentScalePercent:F0}%  [{mode}]", _textStyle); y += 18f;
            }

            if (_mem != null)
            {
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"Doku: {_mem.CurrentTextureMB:F0} MB / Bütçe: {_mem.TextureBudgetMB:F0} MB", _textStyle); y += 18f;
                GUI.Label(new Rect(24f, y, w - 20f, 18f), $"RAM: {_mem.AllocatedRamMB:F0} MB   VRAM: {_mem.TotalVramMB:F0} MB", _textStyle);
            }
        }

        private void EnsureStyles()
        {
            if (_boxStyle != null) return;
            _bgTex = new Texture2D(1, 1);
            _bgTex.SetPixel(0, 0, new Color(0.05f, 0.07f, 0.09f, 0.84f));
            _bgTex.Apply();

            _boxStyle = new GUIStyle(GUI.skin.box) { normal = { background = _bgTex } };
            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.75f, 0.96f, 0.84f) }
            };
            _textStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                normal = { textColor = new Color(0.90f, 0.94f, 0.96f) }
            };
        }
    }
}
