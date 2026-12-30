using UnityEngine;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Controls Unity Texture Streaming mipmap budget (8 GB VRAM safety), global mipmap limit,
    /// and anisotropic filtering.
    /// </summary>
    [DisallowMultipleComponent]
    public class TextureMemoryController : MonoBehaviour
    {
        public int CurrentBudgetMB { get; private set; }
        public int CurrentMipLimit { get; private set; }

        public void Apply(int globalMipmapLimit, int streamingBudgetMB, bool anisotropicEnabled)
        {
            CurrentMipLimit = Mathf.Clamp(globalMipmapLimit, 0, 2);
            CurrentBudgetMB = Mathf.Clamp(streamingBudgetMB, 512, 6144);

            QualitySettings.streamingMipmapsActive = true;
            QualitySettings.streamingMipmapsMemoryBudget = CurrentBudgetMB;
            QualitySettings.streamingMipmapsMaxLevelReduction = 2;
            QualitySettings.streamingMipmapsAddAllCameras = true;
            QualitySettings.globalTextureMipmapLimit = CurrentMipLimit;
            QualitySettings.anisotropicFiltering = anisotropicEnabled
                ? AnisotropicFiltering.ForceEnable
                : AnisotropicFiltering.Disable;
        }
    }
}
