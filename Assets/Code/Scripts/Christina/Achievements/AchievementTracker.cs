using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

// Decides when the player at this PC earns a Steam achievement, and unlocks it through SteamAchievements.
// It listens to events the game already has (Almanac opened, the tutorial's Void hour, items used),
// and a few game scripts report the rest through the static methods below: ducks (CollectibleInteractable),
// Almanac finds (AlmanacDiscovery), shoves (ShoveComponent) and the Iron Maiden (IronMaidenTrap).
// Every check is about the local player only, so nothing goes over the network.
public sealed class AchievementTracker : MonoBehaviour
{
    // Farthest distance at which another player counts as being in a photo.
    const float PhotoMaxDistance = 20f;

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

    bool savedProgressChecked;
    PlayerBody localBody;
    PlayerInventory localInventory;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Create()
    {
        // Why: made from code like PerfLogger, so no scene or prefab has to carry it, and it lives across scene loads.
        var go = new GameObject(nameof(AchievementTracker));
        DontDestroyOnLoad(go);
        go.AddComponent<AchievementTracker>();
    }

    // Why: domain reload is off in the Editor, so the Almanac lists would carry over from the last Play session.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => mapAnomalyIds = null;

    void Awake()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
        InputBridge.OnContextChanged += OnInputContextChanged;
        TutorialManager.OnInitialized += OnTutorialStarted;
        PlayerBody.OnLocalPlayerSpawned += OnLocalPlayerSpawned;
        PlayerBody.OnLocalPlayerDespawned += OnLocalPlayerDespawned;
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
        if (localInventory != null) localInventory.OnItemUsed -= OnLocalItemUsed;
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
    #endregion

    #region Events the game already has
    static void OnInputContextChanged(InputBridge.InputContext context)
    {
        if (context == InputBridge.InputContext.Almanac) SteamAchievements.Unlock(SteamAchievements.OpenAlmanac);
    }

    // Why: the tutorial's Void timer (TutorialManager.voidTimeLimit, one hour) runs out only if the
    // player stays in the Void the whole time.
    static void OnTutorialStarted(TutorialManager tutorial) =>
        tutorial.OnVoidTimerExpired.AddListener(() => SteamAchievements.Unlock(SteamAchievements.TutorialVoidHour));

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
    }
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
