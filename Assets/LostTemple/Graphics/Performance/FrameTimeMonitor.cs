using System;
using Unity.Profiling;
using UnityEngine;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Zero-allocation frame timing and rendering statistics monitor.
    /// Uses real FrameTimingManager GPU/CPU timings (never fakes GPU time with CPU time)
    /// and Unity ProfilerRecorder for render counters.
    /// </summary>
    [DisallowMultipleComponent]
    public class FrameTimeMonitor : MonoBehaviour
    {
        private const int BufferSize = 120;

        public float CurrentFps { get; private set; }
        public float AverageFps { get; private set; }
        public float OnePercentLowFps { get; private set; }
        public float FrameTimeMs { get; private set; }
        public float CpuFrameTimeMs { get; private set; }
        public float GpuFrameTimeMs { get; private set; }
        public bool HasValidGpuTiming { get; private set; }

        public long DrawCalls { get; private set; }
        public long SetPassCalls { get; private set; }
        public long Triangles { get; private set; }
        public long Vertices { get; private set; }

        private readonly float[] _frameTimesMs = new float[BufferSize];
        private readonly float[] _sortedScratch = new float[BufferSize];
        private readonly FrameTiming[] _timings = new FrameTiming[1];
        private int _writeIndex;
        private int _sampleCount;
        private float _statsTimer;

        private ProfilerRecorder _drawCallsRec;
        private ProfilerRecorder _batchesRec;
        private ProfilerRecorder _setPassRec;
        private ProfilerRecorder _trisRec;
        private ProfilerRecorder _vertsRec;

        private void OnEnable()
        {
            _drawCallsRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
            _batchesRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
            _setPassRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
            _trisRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
            _vertsRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
        }

        private void OnDisable()
        {
            if (_drawCallsRec.Valid) _drawCallsRec.Dispose();
            if (_batchesRec.Valid) _batchesRec.Dispose();
            if (_setPassRec.Valid) _setPassRec.Dispose();
            if (_trisRec.Valid) _trisRec.Dispose();
            if (_vertsRec.Valid) _vertsRec.Dispose();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (dt <= 0.0001f || dt > 1.0f) return;

            float ms = dt * 1000f;
            FrameTimeMs = ms;
            CurrentFps = 1000f / ms;

            _frameTimesMs[_writeIndex] = ms;
            _writeIndex = (_writeIndex + 1) % BufferSize;
            if (_sampleCount < BufferSize) _sampleCount++;

            // Real hardware GPU / CPU frame timings (requires DX12/Vulkan/FrameTimingStats enabled)
            FrameTimingManager.CaptureFrameTimings();
            uint count = FrameTimingManager.GetLatestTimings(1, _timings);
            if (count > 0)
            {
                CpuFrameTimeMs = (float)_timings[0].cpuMainThreadFrameTime;
                double gpuMs = _timings[0].gpuFrameTime;
                if (gpuMs > 0.05 && gpuMs < 250.0)
                {
                    GpuFrameTimeMs = (float)gpuMs;
                    HasValidGpuTiming = true;
                }
                else
                {
                    HasValidGpuTiming = false;
                }
            }
            else
            {
                HasValidGpuTiming = false;
            }

            _statsTimer += dt;
            if (_statsTimer >= 0.25f)
            {
                _statsTimer = 0f;
                ComputeRollingStats();
                long dc = _drawCallsRec.Valid ? _drawCallsRec.LastValue : 0;
                if (dc == 0 && _batchesRec.Valid) dc = _batchesRec.LastValue;
                DrawCalls = dc;
                if (_setPassRec.Valid) SetPassCalls = _setPassRec.LastValue;
                if (_trisRec.Valid) Triangles = _trisRec.LastValue;
                if (_vertsRec.Valid) Vertices = _vertsRec.LastValue;
            }
        }

        private void ComputeRollingStats()
        {
            if (_sampleCount == 0) return;

            float sum = 0f;
            for (int i = 0; i < _sampleCount; i++)
            {
                float v = _frameTimesMs[i];
                _sortedScratch[i] = v;
                sum += v;
            }

            float avgMs = sum / _sampleCount;
            AverageFps = avgMs > 0.01f ? 1000f / avgMs : 0f;

            Array.Sort(_sortedScratch, 0, _sampleCount);
            int p99Index = Mathf.Clamp(Mathf.CeilToInt(_sampleCount * 0.99f) - 1, 0, _sampleCount - 1);
            float p99Ms = _sortedScratch[p99Index];
            OnePercentLowFps = p99Ms > 0.01f ? 1000f / p99Ms : 0f;
        }
    }
}
