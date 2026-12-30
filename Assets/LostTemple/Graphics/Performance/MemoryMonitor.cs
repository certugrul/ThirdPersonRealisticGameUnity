using UnityEngine;
using UnityEngine.Profiling;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Low-overhead system RAM, Unity allocator, and GPU Texture Streaming memory monitor.
    /// Sampled every 0.5s with zero per-frame allocations.
    /// </summary>
    [DisallowMultipleComponent]
    public class MemoryMonitor : MonoBehaviour
    {
        public float TotalVramMB { get; private set; }
        public float AllocatedRamMB { get; private set; }
        public float ReservedRamMB { get; private set; }
        public float CurrentTextureMB { get; private set; }
        public float DesiredTextureMB { get; private set; }
        public float TextureBudgetMB { get; private set; }

        private float _timer;

        private void Awake()
        {
            TotalVramMB = SystemInfo.graphicsMemorySize;
            Sample();
        }

        private void Update()
        {
            _timer += Time.unscaledDeltaTime;
            if (_timer >= 0.5f)
            {
                _timer = 0f;
                Sample();
            }
        }

        private void Sample()
        {
            AllocatedRamMB = Profiler.GetTotalAllocatedMemoryLong() / (1024f * 1024f);
            ReservedRamMB = Profiler.GetTotalReservedMemoryLong() / (1024f * 1024f);
            CurrentTextureMB = Texture.currentTextureMemory / (1024f * 1024f);
            DesiredTextureMB = Texture.desiredTextureMemory / (1024f * 1024f);
            TextureBudgetMB = QualitySettings.streamingMipmapsActive
                ? QualitySettings.streamingMipmapsMemoryBudget
                : 0f;
        }
    }
}
