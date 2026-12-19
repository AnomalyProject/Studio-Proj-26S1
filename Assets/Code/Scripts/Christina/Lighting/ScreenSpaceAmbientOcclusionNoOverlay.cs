using UnityEngine.Rendering.Universal;

// URP's SSAO feature, run for base cameras only.
// Why: URP also runs SSAO for overlay cameras. The player's HUD overlay camera (held item and UI) computed a
// second full-screen SSAO every frame, plus a depth copy for it. Renderer.asset uses this class in place of the
// stock feature, with the same settings. URP's build stripping checks "is ScreenSpaceAmbientOcclusion", which
// this class passes, so the SSAO shader variants stay in builds.
public class ScreenSpaceAmbientOcclusionNoOverlay : ScreenSpaceAmbientOcclusion
{
    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        if (renderingData.cameraData.renderType == CameraRenderType.Overlay) return;
        base.AddRenderPasses(renderer, ref renderingData);
    }
}
