using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace LostTemple.Graphics
{
    /// <summary>
    /// GPU-driven HDRP Software Dynamic Resolution controller (TAAU 70%-100%) with hysteresis.
    /// Only adjusts automatically when real hardware GPU timing is available; otherwise falls back cleanly to manual scale.
    /// </summary>
    [DisallowMultipleComponent]
    public class DynamicResolutionController : MonoBehaviour
    {
        [Header("Target Budget (60 FPS = 16.67 ms)")]
        [SerializeField] private float highGpuThresholdMs = 15.5f;
        [SerializeField] private float lowGpuThresholdMs = 11.8f;
        [SerializeField] private float downDelaySeconds = 1.5f;
        [SerializeField] private float upDelaySeconds = 4.0f;
        [SerializeField] private float stepDownPercent = 5f;
        [SerializeField] private float stepUpPercent = 5f;

        public bool IsAutoEnabled => _autoEnabled;
        public float CurrentScalePercent => _currentScalePercent;
        public float MinScalePercent => _minScale;
        public float MaxScalePercent => _maxScale;
        public bool IsGpuTimedActive => _autoEnabled && _frameMonitor != null && _frameMonitor.HasValidGpuTiming;

        private FrameTimeMonitor _frameMonitor;
        private bool _autoEnabled = true;
        private float _minScale = 70f;
        private float _maxScale = 100f;
        private float _currentScalePercent = 100f;
        private float _overBudgetTimer;
        private float _underBudgetTimer;
        private bool _scalerRegistered;

        private void Awake()
        {
            _frameMonitor = GetComponent<FrameTimeMonitor>();
        }

        private void OnEnable()
        {
            EnsureCameraDynamicResFlag();
            RegisterScaler();
        }

        private void OnDisable()
        {
            _currentScalePercent = 100f;
        }

        public void Configure(bool autoEnabled, float minScalePercent, float maxScalePercent, float manualScalePercent)
        {
            _autoEnabled = autoEnabled;
            _minScale = Mathf.Clamp(minScalePercent, 50f, 100f);
            _maxScale = Mathf.Clamp(maxScalePercent, _minScale, 100f);

            if (!autoEnabled)
                _currentScalePercent = SnapToStep(manualScalePercent);
            else
                _currentScalePercent = SnapToStep(_currentScalePercent);

            _overBudgetTimer = 0f;
            _underBudgetTimer = 0f;
            EnsureCameraDynamicResFlag();
            RegisterScaler();
        }

        private float SnapToStep(float percent)
        {
            float snapped = Mathf.Round(percent / 5f) * 5f;
            return Mathf.Clamp(snapped, _minScale, _maxScale);
        }

        private void RegisterScaler()
        {
            if (_scalerRegistered) return;
            DynamicResolutionHandler.SetDynamicResScaler(GetScalePercent, DynamicResScalePolicyType.ReturnsPercentage);
            _scalerRegistered = true;
        }

        private float GetScalePercent()
        {
            return _currentScalePercent;
        }

        private void EnsureCameraDynamicResFlag()
        {
            var cam = Camera.main;
            if (cam == null) return;
            var hd = cam.GetComponent<HDAdditionalCameraData>();
            if (hd != null && !hd.allowDynamicResolution)
                hd.allowDynamicResolution = true;
        }

        private void Update()
        {
            if (!_autoEnabled || _frameMonitor == null || !_frameMonitor.HasValidGpuTiming)
                return;

            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f || dt > 0.5f) return;

            float gpuMs = _frameMonitor.GpuFrameTimeMs;
            if (gpuMs > highGpuThresholdMs)
            {
                _underBudgetTimer = 0f;
                _overBudgetTimer += dt;
                if (_overBudgetTimer >= downDelaySeconds)
                {
                    _overBudgetTimer = 0f;
                    _currentScalePercent = SnapToStep(_currentScalePercent - stepDownPercent);
                }
            }
            else if (gpuMs < lowGpuThresholdMs)
            {
                _overBudgetTimer = 0f;
                _underBudgetTimer += dt;
                if (_underBudgetTimer >= upDelaySeconds)
                {
                    _underBudgetTimer = 0f;
                    _currentScalePercent = SnapToStep(_currentScalePercent + stepUpPercent);
                }
            }
            else
            {
                _overBudgetTimer = 0f;
                _underBudgetTimer = 0f;
            }
        }
    }
}
