using System.Collections.Generic;
using System.Text;
using Steamworks;
using UnityEngine;

// Steam achievements and stats: the API names Steam knows them by, and the calls that unlock them.
// AchievementTracker decides when the player earns one; this class only talks to Steam.
// Why: Steam unlocks achievements only for the account signed in on this PC, so every call here is
// about the local player, and nothing goes over the network.
public static class SteamAchievements
{
    #region API names
    // Why: Steam finds achievements and stats only by these API names, exactly as entered in
    // Steamworks (Stats & Achievements), and players' progress is stored under them. Never rename one
    // after release. Titles and descriptions live in Steamworks and can change at any time.

    // Ducks
    public const string DuckTutorial = "ACH_DUCK_TUTORIAL";         // the Tutorial duck
    public const string DuckOffice = "ACH_DUCK_OFFICE";             // the Sci-Fi Office duck
    public const string DuckTavern = "ACH_DUCK_TAVERN";             // the Pirate Tavern duck
    public const string DuckCathedral = "ACH_DUCK_CATHEDRAL";       // the Cathedral duck
    public const string DuckStore = "ACH_DUCK_STORE";               // the Convenience Store duck
    public const string DuckArcade = "ACH_DUCK_ARCADE";             // The Arcade duck

    // Exploring
    public const string TutorialVoidHour = "ACH_TUTORIAL_VOID_HOUR"; // wait out the hour in the tutorial's Void
    public const string MapAllAnomalies = "ACH_MAP_ALL_ANOMALIES";   // every anomaly of one map in the Almanac
    public const string AllAnomalies = "ACH_ALL_ANOMALIES";          // every anomaly in the Almanac
    public const string OpenAlmanac = "ACH_OPEN_ALMANAC";            // open the Almanac
    public const string IronMaiden = "ACH_IRON_MAIDEN";              // get trapped in The Iron Maiden

    // Runs
    public const string FirstWin = "ACH_FIRST_WIN";                  // win a run
    public const string WinSolo = "ACH_WIN_SOLO";                    // win a run alone
    public const string WinNoDetector = "ACH_WIN_NO_DETECTOR";       // win without using the Anomaly Detector
    public const string WinFlawless = "ACH_WIN_FLAWLESS";            // win without a wrong decision
    public const string VoidEscape = "ACH_VOID_ESCAPE";              // escape The Void
    public const string VoidUnderMinute = "ACH_VOID_UNDER_MINUTE";   // escape The Void in under a minute
    public const string VoidTimeout = "ACH_VOID_TIMEOUT";            // stay in The Void until its timer runs out
    public const string VoidNoCatch = "ACH_VOID_NO_CATCH";           // escape The Void with no one caught
    public const string StalkerCatches = "ACH_STALKER_CATCHES";      // get caught by the Stalker (StalkerCatchesGoal times)

    // Items and other players
    public const string StalkerStun = "ACH_STALKER_STUN";            // stun the Stalker with the Duckhorn
    public const string LureStalker = "ACH_LURE_STALKER";            // distract the Stalker with a Lure Beacon
    public const string KeypadDoor = "ACH_KEYPAD_DOOR";              // open a door with a keypad code
    public const string Shoves = "ACH_SHOVES";                       // shove other players (ShovesGoal times)
    public const string PhotoOfPlayer = "ACH_PHOTO_PLAYER";          // take a photo of another player
    public const string DuckhornHonks = "ACH_DUCKHORN_HONKS";        // honk the Duckhorn (DuckhornHonksGoal times)

    // INT stats that count toward an achievement. Each goal must match the top of the achievement's
    // progress range in Steamworks.
    public const string StatShoves = "STAT_SHOVES";
    public const string StatDuckhornHonks = "STAT_DUCKHORN_HONKS";
    public const string StatStalkerCatches = "STAT_STALKER_CATCHES";
    public const int ShovesGoal = 5;
    public const int DuckhornHonksGoal = 10;
    public const int StalkerCatchesGoal = 20;

    public static readonly string[] All =
    {
        DuckTutorial, DuckOffice, DuckTavern, DuckCathedral, DuckStore, DuckArcade,
        TutorialVoidHour, MapAllAnomalies, AllAnomalies, OpenAlmanac, IronMaiden,
        FirstWin, WinSolo, WinNoDetector, WinFlawless, VoidEscape, VoidUnderMinute, VoidTimeout, VoidNoCatch, StalkerCatches,
        StalkerStun, LureStalker, KeypadDoor, Shoves, PhotoOfPlayer, DuckhornHonks,
    };
    public static readonly string[] AllStats = { StatShoves, StatDuckhornHonks, StatStalkerCatches };
    #endregion

    // Messages already written to the log this session, so each one shows once.
    static readonly HashSet<string> reported = new();
    static bool statsChanged;

    // Why: domain reload is off in the Editor, so statics would carry over from the last Play session.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        reported.Clear();
        statsChanged = false;
    }

    // Why: the release build quits when Steam does not start, so this is false only in the Editor
    // (Steam is off there unless switched on) and in development builds started without Steam.
    static bool SteamReady => SteamManager.Initialized;

    public static bool IsUnlocked(string achievement) =>
        SteamReady && SteamUserStats.GetAchievement(achievement, out bool unlocked) && unlocked;

    // Unlocks an achievement, and Steam shows its pop-up. Does nothing if it is already unlocked.
    public static void Unlock(string achievement)
    {
        if (!SteamReady)
        {
            ReportOnce($"{achievement} earned, but Steam is not running.", warning: false);
            return;
        }
        // Why: GetAchievement fails for an API name Steamworks does not have, or has not published yet.
        if (!SteamUserStats.GetAchievement(achievement, out bool unlocked))
        {
            ReportOnce($"{achievement} earned, but it is not set up in Steamworks.", warning: true);
            return;
        }
        if (unlocked || !SteamUserStats.SetAchievement(achievement)) return;

        // Why: Steam shows the pop-up only after StoreStats, and Valve asks for that call right after
        // an unlock. It also sends any changed stats.
        SteamUserStats.StoreStats();
        statsChanged = false;
        Debug.Log($"[Achievements] Unlocked {achievement}");
    }

    // Adds to a stat that counts toward an achievement, and unlocks the achievement at the goal.
    public static void AddToStat(string stat, int amount, string achievement, int goal)
    {
        if (!SteamReady)
        {
            ReportOnce($"{stat} counted, but Steam is not running.", warning: false);
            return;
        }
        // Why: the count matters only until the achievement unlocks.
        if (IsUnlocked(achievement)) return;
        if (!SteamUserStats.GetStat(stat, out int value))
        {
            ReportOnce($"{stat} counted, but it is not set up in Steamworks.", warning: true);
            return;
        }
        value += amount;
        if (!SteamUserStats.SetStat(stat, value)) return;
        statsChanged = true;
        if (value >= goal) Unlock(achievement);
    }

    // Sends changed stats to Steam's servers. AchievementTracker calls it when a scene loads.
    // Why: Valve rate-limits StoreStats and asks for it at big moments such as a map change, not after
    // every change. Steam also sends what is left when the game closes.
    public static void StoreIfChanged()
    {
        if (!statsChanged || !SteamReady) return;
        SteamUserStats.StoreStats();
        statsChanged = false;
    }

    static void ReportOnce(string message, bool warning)
    {
        if (!reported.Add(message)) return;
        if (warning) Debug.LogWarning("[Achievements] " + message);
        else Debug.Log("[Achievements] " + message);
    }

    #region Development
    // For the dev console: every achievement with its state on this account, then the stats.
    public static string Describe()
    {
        if (!SteamReady) return "Steam is not running.";
        var text = new StringBuilder();
        text.Append("Steamworks has ").Append(SteamUserStats.GetNumAchievements()).Append(" achievements for this game.\n");
        foreach (string achievement in All)
        {
            if (!SteamUserStats.GetAchievement(achievement, out bool unlocked))
            {
                text.Append("  ?   ").Append(achievement).Append(": not in Steamworks\n");
                continue;
            }
            text.Append(unlocked ? "  [x] " : "  [ ] ").Append(achievement)
                .Append(" \"").Append(SteamUserStats.GetAchievementDisplayAttribute(achievement, "name")).Append("\"\n");
        }
        foreach (string stat in AllStats)
        {
            text.Append("  ").Append(stat).Append(" = ")
                .Append(SteamUserStats.GetStat(stat, out int value) ? value.ToString() : "not in Steamworks").Append('\n');
        }
        return text.ToString();
    }

    // Locks one achievement again on this account.
    public static bool Clear(string achievement)
    {
        if (!SteamReady || !SteamUserStats.ClearAchievement(achievement)) return false;
        SteamUserStats.StoreStats();
        return true;
    }

    // Locks every achievement and sets every stat back to 0 on this account. Steam stores it at once.
    public static bool ResetAll() => SteamReady && SteamUserStats.ResetAllStats(true);
    #endregion
}
