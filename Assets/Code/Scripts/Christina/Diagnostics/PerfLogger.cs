using System;
using System.Globalization;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

// Writes short performance lines, tagged [Perf], to the log: Player.log, and through ExceptionLogger
// the Console.log that bug reports attach.
//   PC      once per run: game build, Windows, CPU, RAM, GPU, graphics API and display.
//   <scene> when the player leaves a map or a menu scene: time spent there, average FPS, 1% low,
//           worst frame, frames over 50 and 100 ms, CPU and GPU time per frame, draw batches,
//           garbage collections, peak memory and the graphics settings in use.
//   change  from leaving one scene until 10 s after the next one has loaded: the map-change hitches.
// Why: testers and players can send Player.log from any PC, so we can see how each map runs in the
// release build on hardware we don't have, without a Development Build or the Profiler.
public sealed class PerfLogger : MonoBehaviour
{
    // Why: the first seconds in a new map hold its loading work (textures, shaders, light probes).
    // They go to the change line, so the map's own line shows normal play.
    const double ChangeTailSeconds = 10.0;
    // Why: scenes the player only passes through (Bootstrap) say nothing about play.
    const double MinSegmentSeconds = 5.0;

    sealed class Stats
    {
        // Frame times in 0.1 ms steps up to 100 ms, then 10 ms steps up to 2 s, then one last step.
        const int FineSteps = 1000, CoarseSteps = 190;
        readonly int[] steps = new int[FineSteps + CoarseSteps + 1];

        public int frames, over50, over100;
        public double totalMs, worstMs;
        public double cpuMainMs, cpuRenderMs, gpuMs, batches;
        public int cpuFrames, gpuFrames, batchFrames;
        public long peakMemory;
        public int gcAtStart;

        public double Seconds => totalMs / 1000.0;
        public double AverageFps => frames > 0 ? 1000.0 * frames / totalMs : 0;

        public void Reset()
        {
            Array.Clear(steps, 0, steps.Length);
            frames = over50 = over100 = cpuFrames = gpuFrames = batchFrames = 0;
            totalMs = worstMs = cpuMainMs = cpuRenderMs = gpuMs = batches = 0;
            peakMemory = 0;
            gcAtStart = GC.CollectionCount(0);
        }

        public void AddFrame(double ms)
        {
            frames++;
            totalMs += ms;
            if (ms > worstMs) worstMs = ms;
            if (ms > 50) over50++;
            if (ms > 100) over100++;
            int i = ms < 100 ? (int)(ms * 10)
                : ms < 2000 ? FineSteps + (int)((ms - 100) / 10)
                : FineSteps + CoarseSteps;
            steps[i]++;
        }

        // The frame time that 99% of frames beat. Shown as FPS, this is the usual "1% low".
        public double Percentile99Ms()
        {
            int target = (int)Math.Ceiling(frames * 0.99);
            int seen = 0;
            for (int i = 0; i < steps.Length; i++)
            {
                seen += steps[i];
                if (seen < target) continue;
                double top = i < FineSteps ? (i + 1) * 0.1
                    : i < FineSteps + CoarseSteps ? 100 + (i - FineSteps + 1) * 10.0
                    : worstMs;
                return Math.Min(top, worstMs);
            }
            return worstMs;
        }
    }

    readonly Stats segment = new Stats();
    readonly Stats change = new Stats();
    readonly FrameTiming[] timing = new FrameTiming[1];
    ProfilerRecorder batchesRecorder;
    ProfilerRecorder memoryRecorder;

    string segmentName;
    bool changeOpen;
    string changeFrom, changeTo;
    double changeEndsAt;
    bool sceneEvent = true;
    double lastFrameTime = -1;
    bool wasFocused;
    bool pcLineWritten;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        // Why: made from code, so no scene or prefab has to carry it, and it lives across scene loads.
        var go = new GameObject(nameof(PerfLogger));
        DontDestroyOnLoad(go);
        go.AddComponent<PerfLogger>();
    }

    void Awake()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.sceneUnloaded += OnSceneUnloaded;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
        // Why: both counters work in release players too (Unity 6000.3, profiler counters reference).
        batchesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        memoryRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
    }

    // Why: OnDestroy, the pair of Awake. Domain reload is off in the Editor, so a handler left on these
    // static events would outlive Play mode (analyzer warning UDR0005).
    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneUnloaded -= OnSceneUnloaded;
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        batchesRecorder.Dispose();
        memoryRecorder.Dispose();
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode) => sceneEvent = true;
    void OnSceneUnloaded(Scene scene) => sceneEvent = true;
    void OnActiveSceneChanged(Scene from, Scene to) => sceneEvent = true;

    void Update()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        double ms = (now - lastFrameTime) * 1000.0;
        bool firstFrame = lastFrameTime < 0;
        lastFrameTime = now;

        // Why: frames while the game is alt-tabbed say nothing about it, and the first frame back can
        // hold the whole time away. The Editor is left out: its Game view often lacks focus in tests.
        bool focused = Application.isEditor || Application.isFocused;
        bool count = !firstFrame && focused && wasFocused;
        wasFocused = focused;

        if (sceneEvent)
        {
            sceneEvent = false;
            CheckScene(now);
        }
        if (changeOpen && now >= changeEndsAt) EndChange();

        // Why: the frame timings need a capture every frame. In a release build they come only with
        // Player Settings > Frame Timing Stats on; development builds and the Editor always have them.
        FrameTimingManager.CaptureFrameTimings();
        if (!count) return;

        Stats s = changeOpen ? change : segment;
        s.AddFrame(ms);
        if (FrameTimingManager.GetLatestTimings(1, timing) > 0)
        {
            FrameTiming t = timing[0];
            if (t.cpuMainThreadFrameTime > 0)
            {
                s.cpuMainMs += t.cpuMainThreadFrameTime;
                s.cpuRenderMs += t.cpuRenderThreadFrameTime;
                s.cpuFrames++;
            }
            if (t.gpuFrameTime > 0)
            {
                s.gpuMs += t.gpuFrameTime;
                s.gpuFrames++;
            }
        }
        if (batchesRecorder.Valid && batchesRecorder.LastValue > 0)
        {
            s.batches += batchesRecorder.LastValue;
            s.batchFrames++;
        }
        if (memoryRecorder.Valid && memoryRecorder.LastValue > s.peakMemory) s.peakMemory = memoryRecorder.LastValue;
    }

    void OnApplicationQuit()
    {
        if (changeOpen) WriteChangeLine(cutShort: true);
        else WriteSegmentLine();
        // Why: ExceptionLogger writes Console.log about once per second and on Application.quitting,
        // which can run before this method. Flushing again puts these last lines in the file.
        ExceptionLogger.Flush();
    }

    void CheckScene(double now)
    {
        string name = CurrentSceneName();
        if (name == segmentName) return;
        if (segmentName == null)
        {
            segmentName = name;
            segment.Reset();
            return;
        }
        if (!changeOpen)
        {
            WriteSegmentLine();
            changeOpen = true;
            changeFrom = segmentName;
            change.Reset();
        }
        // Why: a map change is an unload, a few frames with no map, then a load. The window stays open
        // until 10 s after the last of these steps, so it holds all of them in one line.
        changeTo = name;
        changeEndsAt = now + ChangeTailSeconds;
        segmentName = name;
    }

    void EndChange()
    {
        WriteChangeLine(cutShort: false);
        changeOpen = false;
        segment.Reset();
    }

    // The map if one is loaded (maps load additively into the gameplay scene), else the active scene.
    static string CurrentSceneName()
    {
        string map = null;
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            if (scene.isLoaded && scene.name.StartsWith("map_", StringComparison.Ordinal)) map = scene.name;
        }
        return map ?? SceneManager.GetActiveScene().name;
    }

    void WriteSegmentLine()
    {
        Stats s = segment;
        if (segmentName == null || s.Seconds < MinSegmentSeconds) return;
        WritePcLineOnce();
        var sb = new StringBuilder(320);
        sb.Append("[Perf] ").Append(segmentName)
            .Append(" | ").Append(Num(s.Seconds / 60.0, 1)).Append(" min")
            .Append(" | avg ").Append(Num(s.AverageFps, 0)).Append(" fps")
            .Append(" | 1% low ").Append(Num(1000.0 / Math.Max(s.Percentile99Ms(), 0.1), 0)).Append(" fps")
            .Append(" | worst ").Append(Num(s.worstMs, 0)).Append(" ms")
            .Append(" | >50 ms ").Append(s.over50)
            .Append(" | >100 ms ").Append(s.over100);
        if (s.cpuFrames > 0)
            sb.Append(" | CPU main ").Append(Num(s.cpuMainMs / s.cpuFrames, 1))
                .Append(" ms, render ").Append(Num(s.cpuRenderMs / s.cpuFrames, 1)).Append(" ms");
        else sb.Append(" | CPU n/a");
        if (s.gpuFrames > 0) sb.Append(" | GPU ").Append(Num(s.gpuMs / s.gpuFrames, 1)).Append(" ms");
        else sb.Append(" | GPU n/a");
        if (s.batchFrames > 0) sb.Append(" | batches ").Append(Num(s.batches / s.batchFrames, 0));
        sb.Append(" | GC ").Append(GC.CollectionCount(0) - s.gcAtStart);
        AppendMemory(sb, s);
        sb.Append(" | ").Append(SettingsText());
        Debug.Log(sb.ToString());
    }

    void WriteChangeLine(bool cutShort)
    {
        Stats s = change;
        if (s.frames == 0) return;
        WritePcLineOnce();
        var sb = new StringBuilder(200);
        sb.Append("[Perf] change ").Append(changeFrom).Append(" -> ").Append(changeTo)
            .Append(" | ").Append(Num(s.Seconds, 1)).Append(" s")
            .Append(" | worst ").Append(Num(s.worstMs, 0)).Append(" ms")
            .Append(" | >50 ms ").Append(s.over50)
            .Append(" | >100 ms ").Append(s.over100)
            .Append(" | avg ").Append(Num(s.AverageFps, 0)).Append(" fps");
        AppendMemory(sb, s);
        if (cutShort) sb.Append(" | cut short by quit");
        Debug.Log(sb.ToString());
    }

    void WritePcLineOnce()
    {
        if (pcLineWritten) return;
        pcLineWritten = true;
        Resolution display = Screen.currentResolution;
        var sb = new StringBuilder(400);
        sb.Append("[Perf] PC | ").Append(Application.productName).Append(' ').Append(Application.version)
            .Append(Application.isEditor ? " Editor" : Debug.isDebugBuild ? " development build" : " release");
        int steamBuild = SteamBuildId();
        if (steamBuild > 0) sb.Append(" | Steam build ").Append(steamBuild);
        sb.Append(" | ").Append(Clean(SystemInfo.operatingSystem))
            .Append(" | CPU ").Append(Clean(SystemInfo.processorType)).Append(", ").Append(SystemInfo.processorCount).Append(" threads")
            .Append(" | RAM ").Append(Num(SystemInfo.systemMemorySize / 1024.0, 0)).Append(" GB")
            .Append(" | GPU ").Append(Clean(SystemInfo.graphicsDeviceName))
            .Append(", ").Append(Num(SystemInfo.graphicsMemorySize / 1024.0, 0)).Append(" GB")
            .Append(" | ").Append(SystemInfo.graphicsDeviceVersion)
            .Append(" | display ").Append(display.width).Append('x').Append(display.height)
            .Append(" @ ").Append(Num(display.refreshRateRatio.value, 0)).Append(" Hz");
        Debug.Log(sb.ToString());
    }

    static int SteamBuildId()
    {
        // Why: the build number Steamworks shows for each upload, so a log can be matched to its build.
        try { return SteamManager.Initialized ? Steamworks.SteamApps.GetAppBuildId() : 0; }
        catch (Exception) { return 0; }
    }

    static void AppendMemory(StringBuilder sb, Stats s)
    {
        if (s.peakMemory > 0) sb.Append(" | memory peak ").Append(Num(s.peakMemory / 1073741824.0, 2)).Append(" GB");
    }

    static string SettingsText()
    {
        string[] names = QualitySettings.names;
        int level = QualitySettings.GetQualityLevel();
        var sb = new StringBuilder(80);
        sb.Append(level >= 0 && level < names.Length ? names[level] : level.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(Screen.width).Append('x').Append(Screen.height)
            .Append(' ').Append(Screen.fullScreenMode)
            .Append(" vsync ").Append(QualitySettings.vSyncCount);
        if (Application.targetFrameRate > 0) sb.Append(" cap ").Append(Application.targetFrameRate);
        return sb.ToString();
    }

    // Why: Windows reports names like "AMD Ryzen 5 7600X 6-Core Processor " with stray spaces.
    static string Clean(string text) =>
        string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

    // Why: invariant culture, so a PC set to Greek or German still writes 7.9 and not 7,9.
    static string Num(double value, int decimals) =>
        value.ToString(decimals == 0 ? "0" : decimals == 1 ? "0.0" : "0.00", CultureInfo.InvariantCulture);
}
