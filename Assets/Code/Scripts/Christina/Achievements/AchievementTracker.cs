using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

// Decides when the player at this PC earns a Steam achievement, and unlocks it through SteamAchievements.
// It listens to events the game already has (Almanac opened, the tutorial's Void hour, items used, and
// GameManager's run and Void events), and a few game scripts report the rest through the static methods
// below: ducks (CollectibleInteractable), Almanac finds (AlmanacDiscovery), shoves (ShoveComponent), the
// Iron Maiden (IronMaidenTrap), the Stalker's catches (EnemyPawn), Duckhorn stuns (DuckhornGadget),
// Lure Beacon distractions (LureItem) and keypad codes (KeypadInteractable).
// Each PC decides for its own player from events that every PC already gets. Only a stun, a distraction
// and a keypad code are known to the server alone, so those scripts send a short message for them.
// In the tutorial only the tutorial's own achievements count; every other one comes from the levels.
public sealed class AchievementTracker : MonoBehaviour
{
    // Farthest distance at which another player counts as being in a photo.
    const float PhotoMaxDistance = 20f;

    // Seconds on the Void timer below which leaving The Void counts as under a minute.
    const int VoidQuickEscapeSeconds = 60;

    // Duck collectibles by CollectibleSO.ID (the asset's GUID, which the save keeps), and their achievements.
    static readonly Dictionary<string, string> duckAchievements = new()
    {
        ["8c9cb6985fc2fb94a9a578f7d93a2f3b"] = SteamAchievements.DuckTutorial,  // Mr. Ducker Gentleduck, Tutorial
        ["70149ac413af3734ba2900c1ade0e0ff"] = SteamAchievements.DuckOffice,    // Snatchy McQuackers, Sci-Fi Office
        ["5a35d63470ba5e74bb73510c18beef34"] = SteamAchievements.DuckTavern,    // Duck Rogers, Pirate Tavern
        ["bbbe1c42904411841829a38c5ea2bbfd"] = SteamAchievements.DuckCathedral, // Scenty McDuck, Cathedral
        ["665ff90ced9a9ae4980e46eaf3352c7d"] = SteamAchievements.DuckStore,     // Squeaky Cleany, Convenience Store
        ["a2103fa14d48fc942b525626506cef40"] = SteamAchievements.DuckArcade,    // Punching Duck, The Arcade
    };

    // Resources folders that hold each map's anomaly entries for the Almanac.
    // Why: AlmanacEntrySO has no map field; each map's entries sit in a folder of their own.
    static readonly string[] mapAnomalyFolders =
    {
        "Almanac/Anomaly Entries/Arcade Alamanac Anomaly Entries",
        "Almanac/Anomaly Entries/Cathedral Almanac Anomaly Entries",
        "Almanac/Anomaly Entries/Convenience Store Anomalies Almanac Entries",
        "Almanac/Anomaly Entries/Pirate Tavern Almanac Anomaly Entries",
        "Almanac/Anomaly Entries/Pizzeria Almanac Entries",
        "Almanac/Anomaly Entries/Scifi Office Anomalies Almanac Entries",
    };
    static List<HashSet<string>> mapAnomalyIds;

    static AchievementTracker instance;

    // The tutorial being played, if any. Unity reports it as null once its scene has unloaded.
    static TutorialManager currentTutorial;

    bool savedProgressChecked;
    PlayerBody localBody;
    PlayerInventory localInventory;

    // The run being played: from the lobby elevator (or "play again" in the Win Room) to the Win Room.
    GameManager game;
    SessionReconnectService reconnectService;
    bool runActive;
    bool runSeenWhole;        // false once this PC lost its connection during the run
    int runProgress;          // correct decisions so far
    bool runHadWrongDecision;
    bool runUsedDetector;     // the local player finished a scan with the Anomaly Detector
    int runMostPlayers;

    // The team's current visit to The Void, GameManager's punishment room.
    bool inVoid;
    bool voidSeenWhole;
    int voidSeconds;          // seconds on the Void timer, one per tick
    bool voidHadCatch;        // the Stalker caught someone during this visit

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        // Why: made from code like PerfLogger, so no scene or prefab has to carry it, and it lives across scene loads.
        var go = new GameObject(nameof(AchievementTracker));
        DontDestroyOnLoad(go);
        go.AddComponent<AchievementTracker>();
    }

    // Why: domain reload is off in the Editor, so statics would carry over from the last Play session.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        mapAnomalyIds = null;
        instance = null;
        currentTutorial = null;
    }

    void Awake()
    {
        instance = this;
        SceneManager.sceneLoaded += OnSceneLoaded;
        InputBridge.OnContextChanged += OnInputContextChanged;
        TutorialManager.OnInitialized += OnTutorialStarted;
        PlayerBody.OnLocalPlayerSpawned += OnLocalPlayerSpawned;
        PlayerBody.OnLocalPlayerDespawned += OnLocalPlayerDespawned;
        GameManager.OnInitialized += OnGameStarted;
        GameManager.OnDestroyed += OnGameEnded;
        if (Debug.isDebugBuild) RegisterDevCommands();
    }

    // Why: OnDestroy, the pair of Awake. Domain reload is off in the Editor, so a handler left on
    // these static events would outlive Play mode.
    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        InputBridge.OnContextChanged -= OnInputContextChanged;
        TutorialManager.OnInitialized -= OnTutorialStarted;
        PlayerBody.OnLocalPlayerSpawned -= OnLocalPlayerSpawned;
        PlayerBody.OnLocalPlayerDespawned -= OnLocalPlayerDespawned;
        GameManager.OnInitialized -= OnGameStarted;
        GameManager.OnDestroyed -= OnGameEnded;
        if (localInventory != null) localInventory.OnItemUsed -= OnLocalItemUsed;
        StopWatchingGame();
        if (reconnectService != null) reconnectService.OnConnectionLost -= OnConnectionLost;
        if (instance == this) instance = null;
    }

    void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        // Why: here and not in Awake, because SteamManager comes from the Bootstrap scene and asking for
        // it earlier would make a second one. Players who found ducks or anomalies before achievements
        // existed get those achievements now.
        if (!savedProgressChecked)
        {
            savedProgressChecked = true;
            foreach (var duck in duckAchievements)
            {
                if (RefrenceManager.CurrentSave.collectiblesGathered.Contains(duck.Key)) SteamAchievements.Unlock(duck.Value);
            }
            CheckAlmanac();
        }
        SteamAchievements.StoreIfChanged();
    }

    #region Reported by game scripts
    // CollectibleInteractable: the local player picked up a collectible.
    public static void CollectibleGathered(CollectibleSO collectible)
    {
        if (collectible != null && duckAchievements.TryGetValue(collectible.ID, out string achievement))
        {
            SteamAchievements.Unlock(achievement);
        }
    }

    // AlmanacDiscovery: a new entry went into this PC's Almanac.
    public static void AlmanacEntryDiscovered(AlmanacEntrySO entry)
    {
        if (entry != null && entry.EntryType == AlmanacType.Anomalies) CheckAlmanac();
    }

    // ShoveComponent: a shove hit another player.
    public static void ShoveLanded(ShoveComponent shover)
    {
        // Why: the tutorial's MockStalker shoves with the same component, and only the local player's own shoves count.
        PlayerBody me = PlayerBody.localPlayerBody;
        if (shover == null || me == null || shover.gameObject != me.gameObject) return;
        SteamAchievements.AddToStat(SteamAchievements.StatShoves, 1, SteamAchievements.Shoves, SteamAchievements.ShovesGoal);
    }

    // IronMaidenTrap: the trap closed. That happens on every PC, so this checks whether the local
    // player is the one inside.
    public static void IronMaidenClosed(IronMaidenTrap trap)
    {
        PlayerBody me = PlayerBody.localPlayerBody;
        if (trap != null && me != null && IsInsideTrap(trap, me)) SteamAchievements.Unlock(SteamAchievements.IronMaiden);
    }

    // DuckhornGadget: a honk by the local player stunned the Stalker.
    public static void StalkerStunned() => SteamAchievements.Unlock(SteamAchievements.StalkerStun);

    // LureItem: a Lure Beacon the local player placed drew the Stalker to it.
    public static void StalkerLured() => SteamAchievements.Unlock(SteamAchievements.LureStalker);

    // KeypadInteractable: the local player typed a digit of a code that opened a door.
    public static void KeypadCodeEntered()
    {
        // Why: the tutorial's Void has a keypad too, and outside its own achievements the tutorial does not count.
        if (currentTutorial != null) return;
        SteamAchievements.Unlock(SteamAchievements.KeypadDoor);
    }

    // EnemyPawn: the Stalker caught a player and sent them to a respawn point. Every PC gets this.
    public static void StalkerCaught(PlayerBody player)
    {
        if (player == null || instance == null) return;
        if (instance.inVoid) instance.voidHadCatch = true;
        if (player == PlayerBody.localPlayerBody)
        {
            SteamAchievements.AddToStat(SteamAchievements.StatStalkerCatches, 1, SteamAchievements.StalkerCatches, SteamAchievements.StalkerCatchesGoal);
        }
    }
    #endregion

    #region Events the game already has
    static void OnInputContextChanged(InputBridge.InputContext context)
    {
        if (context == InputBridge.InputContext.Almanac) SteamAchievements.Unlock(SteamAchievements.OpenAlmanac);
    }

    // Why: the tutorial's Void timer (TutorialManager.voidTimeLimit, one hour) runs out only if the
    // player stays in the Void the whole time.
    static void OnTutorialStarted(TutorialManager tutorial)
    {
        currentTutorial = tutorial;
        tutorial.OnVoidTimerExpired.AddListener(() => SteamAchievements.Unlock(SteamAchievements.TutorialVoidHour));
    }

    void OnLocalPlayerSpawned(PlayerBody body)
    {
        if (localInventory != null) localInventory.OnItemUsed -= OnLocalItemUsed;
        localBody = body;
        localInventory = body.GetComponentInChildren<PlayerInventory>(true);
        if (localInventory != null) localInventory.OnItemUsed += OnLocalItemUsed;
    }

    void OnLocalPlayerDespawned(PlayerBody body)
    {
        if (body != localBody) return;
        if (localInventory != null) localInventory.OnItemUsed -= OnLocalItemUsed;
        localInventory = null;
        localBody = null;
    }

    // PlayerInventory raises this on the owner's PC after an item was used successfully.
    void OnLocalItemUsed(ItemData item)
    {
        if (item == null || localBody == null) return;
        if (item.ItemPrefab is DuckhornGadget)
        {
            SteamAchievements.AddToStat(SteamAchievements.StatDuckhornHonks, 1, SteamAchievements.DuckhornHonks, SteamAchievements.DuckhornHonksGoal);
        }
        else if (item.ItemPrefab is PolaroidGadget && IsAnotherPlayerInView(localBody))
        {
            SteamAchievements.Unlock(SteamAchievements.PhotoOfPlayer);
        }
        // Why: a use is reported only after a whole scan, and the detector does not scan in The Void or the Win Room.
        else if (item.ItemPrefab is AnomalyDetector)
        {
            runUsedDetector = true;
        }
    }
    #endregion

    #region Runs, The Void and the Stalker
    // GameManager comes with the gameplay scene, and its events reach every PC in the session.
    void OnGameStarted(GameManager manager)
    {
        // Why: the host gets this twice for one GameManager (spawned as server, then as client), and a
        // client that reconnects gets it again for the same one. Neither starts a new run.
        if (manager == null || manager == game) return;
        StopWatchingGame();
        game = manager;
        game.OnGameReset.AddListener(OnRunStarted);
        game.OnProgressChanged.AddListener(OnProgressChanged);
        game.OnWrongDecision.AddListener(OnVoidEntered);
        game.OnPunishmentTimerTick.AddListener(OnVoidTimerTick);
        game.OnPunishmentTimerExpired.AddListener(OnVoidTimerExpired);
        game.OnGameWon.AddListener(OnRunWon);
        if (game.AnomalyManager != null) game.AnomalyManager.OnStateChanged += OnRoomChanged;
        WatchConnection();
        // Why: players join only in the lobby, so a new GameManager means a new run. The server's own
        // OnGameReset for it can go out before a client has this object, so it may never arrive there.
        OnRunStarted();
    }

    void OnGameEnded(GameManager manager)
    {
        if (manager == game) StopWatchingGame();
    }

    void StopWatchingGame()
    {
        if (game != null)
        {
            game.OnGameReset.RemoveListener(OnRunStarted);
            game.OnProgressChanged.RemoveListener(OnProgressChanged);
            game.OnWrongDecision.RemoveListener(OnVoidEntered);
            game.OnPunishmentTimerTick.RemoveListener(OnVoidTimerTick);
            game.OnPunishmentTimerExpired.RemoveListener(OnVoidTimerExpired);
            game.OnGameWon.RemoveListener(OnRunWon);
            if (game.AnomalyManager != null) game.AnomalyManager.OnStateChanged -= OnRoomChanged;
        }
        game = null;
        runActive = false;
        inVoid = false;
    }

    void WatchConnection()
    {
        if (reconnectService != null) return;
        reconnectService = FindFirstObjectByType<SessionReconnectService>(FindObjectsInactive.Include);
        if (reconnectService != null) reconnectService.OnConnectionLost += OnConnectionLost;
    }

    // Why: while a client is cut off it misses what the server sends (a wrong decision, a catch, the
    // Void timer), so the run and the Void visit it is in can no longer be judged in full.
    void OnConnectionLost()
    {
        runSeenWhole = false;
        voidSeenWhole = false;
    }

    void OnRunStarted()
    {
        runActive = true;
        runSeenWhole = true;
        runProgress = 0;
        runHadWrongDecision = false;
        runUsedDetector = false;
        runMostPlayers = 0;
        inVoid = false;
        CountPlayers();
    }

    void OnProgressChanged(int progress)
    {
        runProgress = progress;
        CountPlayers();
    }

    void OnRoomChanged(AnomalyManager.RoomState room)
    {
        CountPlayers();
        // Why: OnWrongDecision, which starts a Void visit, comes just after the change to the Void room itself.
        if (!inVoid || room == AnomalyManager.RoomState.PunishmentRoom) return;
        inVoid = false;
        // Why: from The Void only the exit elevator leads to a normal or an anomaly room. When the
        // timer runs out, the session goes back to the lobby instead.
        if (room != AnomalyManager.RoomState.NormalRoom && room != AnomalyManager.RoomState.AnomalyRoom) return;
        SteamAchievements.Unlock(SteamAchievements.VoidEscape);
        if (!voidSeenWhole) return;
        if (voidSeconds < VoidQuickEscapeSeconds) SteamAchievements.Unlock(SteamAchievements.VoidUnderMinute);
        if (!voidHadCatch) SteamAchievements.Unlock(SteamAchievements.VoidNoCatch);
    }

    // A wrong decision always sends the team to The Void.
    void OnVoidEntered()
    {
        runHadWrongDecision = true;
        inVoid = true;
        voidSeenWhole = true;
        voidSeconds = 0;
        voidHadCatch = false;
    }

    // Why: the Void timer ticks once a second from the moment the doors open and stops when an
    // elevator is used, so its ticks give the time the team took to leave.
    void OnVoidTimerTick(float secondsLeft)
    {
        if (inVoid) voidSeconds++;
    }

    void OnVoidTimerExpired()
    {
        inVoid = false;
        SteamAchievements.Unlock(SteamAchievements.VoidTimeout);
    }

    void OnRunWon()
    {
        // Why: the dev console's `win` command opens the Win Room without the decisions, so it gives nothing.
        if (game == null || runProgress < game.CorrectDecisionsToWin()) return;
        SteamAchievements.Unlock(SteamAchievements.FirstWin);
        if (runActive && runSeenWhole)
        {
            CountPlayers();
            if (runMostPlayers == 1) SteamAchievements.Unlock(SteamAchievements.WinSolo);
            if (!runUsedDetector) SteamAchievements.Unlock(SteamAchievements.WinNoDetector);
            if (!runHadWrongDecision) SteamAchievements.Unlock(SteamAchievements.WinFlawless);
        }
        runActive = false;
    }

    // Why: no one can join during a run, but a player can leave, so this keeps the most players seen
    // at the start, at each room and at the end.
    void CountPlayers() => runMostPlayers = Mathf.Max(runMostPlayers, PlayerBody.ActivePlayers.Count(p => p != null));
    #endregion

    #region Checks
    static void CheckAlmanac()
    {
        Dictionary<string, bool> found = RefrenceManager.CurrentSave.almanacEntries;
        if (MapAnomalyIds.Any(ids => ids.Count > 0 && ids.All(found.ContainsKey)))
        {
            SteamAchievements.Unlock(SteamAchievements.MapAllAnomalies);
        }
        List<AlmanacEntrySO> anomalies = AlmanacRegistry.Registry.Where(e => e.EntryType == AlmanacType.Anomalies).ToList();
        if (anomalies.Count > 0 && anomalies.All(e => found.ContainsKey(e.ID)))
        {
            SteamAchievements.Unlock(SteamAchievements.AllAnomalies);
        }
    }

    static List<HashSet<string>> MapAnomalyIds
    {
        get
        {
            if (mapAnomalyIds != null) return mapAnomalyIds;
            mapAnomalyIds = new List<HashSet<string>>();
            foreach (string folder in mapAnomalyFolders)
            {
                var ids = new HashSet<string>(Resources.LoadAll<AlmanacEntrySO>(folder)
                    .Where(e => e.EntryType == AlmanacType.Anomalies).Select(e => e.ID));
                if (ids.Count == 0) Debug.LogWarning($"[Achievements] No Almanac anomalies in Resources/{folder}. Was the folder renamed?");
                mapAnomalyIds.Add(ids);
            }
            return mapAnomalyIds;
        }
    }

    // Whether the player is inside the area that closes this trap. The server closes it when a player
    // enters an EventVolume whose TriggerEntered calls IronMaidenTrap.InvokeTrigger.
    static bool IsInsideTrap(IronMaidenTrap trap, PlayerBody player)
    {
        CharacterController body = player.Movement.Controller;
        foreach (EventVolume volume in FindObjectsByType<EventVolume>(FindObjectsSortMode.None))
        {
            UnityEvent entered = volume.TriggerEntered;
            for (int i = 0; i < entered.GetPersistentEventCount(); i++)
            {
                if (entered.GetPersistentTarget(i) != trap || !volume.TryGetComponent(out Collider area)) continue;
                // Why: the call that closes the trap reaches clients a moment after the server saw the
                // player enter, so the area gets a small margin.
                Bounds bounds = area.bounds;
                bounds.Expand(0.4f);
                if (bounds.Intersects(body.bounds)) return true;
            }
        }
        return false;
    }

    // Whether another player shows in this player's view: head or chest on screen, close enough, not
    // behind a wall and not invisible. Checked when a Polaroid photo is taken.
    static bool IsAnotherPlayerInView(PlayerBody photographer)
    {
        Camera view = photographer.PlayerCamera;
        if (view == null) return false;
        foreach (PlayerBody other in PlayerBody.ActivePlayers)
        {
            if (other == null || other == photographer || !other.isActiveAndEnabled) continue;
            if (other.Invis != null && other.Invis.IsInvis) continue;
            CharacterController body = other.Movement.Controller;
            Vector3 center = body.transform.TransformPoint(body.center);
            float halfHeight = body.height * 0.5f * body.transform.lossyScale.y;
            if (CanSee(view, center + Vector3.up * (halfHeight * 0.75f), photographer, other)
                || CanSee(view, center + Vector3.up * (halfHeight * 0.3f), photographer, other)) return true;
        }
        return false;
    }

    static bool CanSee(Camera view, Vector3 point, PlayerBody photographer, PlayerBody other)
    {
        Vector3 onScreen = view.WorldToViewportPoint(point);
        if (onScreen.z <= 0f || onScreen.z > PhotoMaxDistance || onScreen.x < 0f || onScreen.x > 1f || onScreen.y < 0f || onScreen.y > 1f) return false;

        Vector3 eye = view.transform.position;
        Vector3 toPoint = point - eye;
        float distance = toPoint.magnitude;
        RaycastHit[] hits = Physics.RaycastAll(eye, toPoint / distance, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits.OrderBy(h => h.distance))
        {
            // Why: the photographer's own colliders (body, held item) can sit between the camera and the view.
            PlayerBody owner = hit.collider.GetComponentInParent<PlayerBody>();
            if (owner != null && owner == photographer) continue;
            return owner == other;
        }
        return true;
    }
    #endregion

    #region Dev console
    // Development builds and the Editor only. Every command acts on the Steam account signed in on this PC.
    static void RegisterDevCommands()
    {
        DevConsole.RegisterCommand("ach", new DevConsole.CommandData(
            "Lists the Steam achievements and stats of this account.",
            args => Debug.Log("[Achievements]\n" + SteamAchievements.Describe())));
        DevConsole.RegisterCommand("achunlock", new DevConsole.CommandData(
            "Unlocks a Steam achievement, to test Steam's pop-up.",
            args =>
            {
                if (args.Length == 0) { Debug.Log("[Achievements] Give the API name, like ACH_DUCK_OFFICE."); return; }
                SteamAchievements.Unlock(args[0].ToUpperInvariant());
            },
            "Takes the API name, like ACH_DUCK_OFFICE."));
        DevConsole.RegisterCommand("achreset", new DevConsole.CommandData(
            "Locks a Steam achievement again. With no name it locks all of them and sets the stats to 0.",
            args =>
            {
                bool done = args.Length > 0 ? SteamAchievements.Clear(args[0].ToUpperInvariant()) : SteamAchievements.ResetAll();
                Debug.Log(done ? "[Achievements] Reset done." : "[Achievements] Reset failed: is Steam running, and is the name right?");
            },
            "Optional: the API name, like ACH_DUCK_OFFICE."));
    }
    #endregion
}
