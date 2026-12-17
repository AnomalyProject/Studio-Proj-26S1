using UnityEngine;

// Rebuilds the light probe network after a scene with light probes is loaded or unloaded additively.
// Why: maps are loaded additively (AnomalyManager, through PurrNet's scene module). Unity's docs say
// that after such a load or unload the probe tetrahedra must be rebuilt by script when
// LightProbes.needsRetetrahedralization fires, or players and items keep the lighting of the old
// probe set. In Editor Play mode (Unity 6000.3) the event did not fire and Unity rebuilt them on its
// own, so this handler is for the build, where the docs apply.
public static class LightProbeRefresher
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Init()
    {
        // Why: domain reload is off in Enter Play Mode Options, so the handler from the last Play
        // session can still be attached. Removing it first keeps it to one call per event.
        LightProbes.needsRetetrahedralization -= Retetrahedralize;
        LightProbes.needsRetetrahedralization += Retetrahedralize;
    }

    // Why: the async version, so the rebuild does not stall the frame that finishes a map load.
    static void Retetrahedralize() => LightProbes.TetrahedralizeAsync();
}
