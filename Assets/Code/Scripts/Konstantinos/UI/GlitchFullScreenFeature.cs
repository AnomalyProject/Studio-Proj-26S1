using UnityEngine;
using UnityEngine.Rendering.Universal;

// Why: the stock Full Screen Pass runs on every camera, every frame, even when the glitch is invisible.
// This subclass adds the pass only while the glitch is visible.
public class GlitchFullScreenFeature : FullScreenPassRendererFeature
{
    // Why: written by the local player's StalkerGlitchController; 0 means the pass would change nothing.
    public static float Intensity;

    // Why: domain reload is off in this project, so statics survive between play sessions.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Intensity = 0f;

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        // Why: at zero intensity the glitch shader returns the image unchanged, so the color copy and
        // the pass are wasted. While the glitch is visible it still runs on every camera, as before:
        // the world gets it from the Base and the HUD Camera (the tuned look), and the Polaroid preview keeps it.
        if (Intensity <= 0f) return;

        base.AddRenderPasses(renderer, ref renderingData);
    }
}
