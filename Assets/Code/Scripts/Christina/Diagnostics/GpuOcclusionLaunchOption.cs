using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Turns GPU occlusion culling on or off for one run, from a launch option: -gpuocclusion off (or on).
// Why: in the Editor, turning it off cut draw calls by about 23%, but it may cost GPU time, and only a
// release build on players' hardware can tell which wins. Testers add the option in Steam > Properties >
// Launch Options and compare the [Perf] lines with a normal run. Without the option nothing changes.
public static class GpuOcclusionLaunchOption
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Apply()
    {
#if !UNITY_EDITOR
        // Why: in the Editor this would change the URP assets on disk; launch options only exist in builds.
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "-gpuocclusion", StringComparison.OrdinalIgnoreCase)) continue;

            string value = args[i + 1];
            bool on = !(string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) || value == "0");

            // Why: each quality level has its own URP asset, and Settings can switch level during the run.
            for (int q = 0; q < QualitySettings.count; q++)
                if (QualitySettings.GetRenderPipelineAssetAt(q) is UniversalRenderPipelineAsset urp)
                    urp.gpuResidentDrawerEnableOcclusionCullingInCameras = on;
            if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset fallback)
                fallback.gpuResidentDrawerEnableOcclusionCullingInCameras = on;

            Debug.Log($"[Perf] GPU occlusion culling {(on ? "on" : "off")} (launch option -gpuocclusion {value})");
            return;
        }
#endif
    }
}
