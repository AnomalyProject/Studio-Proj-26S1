using PurrNet;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public class TextChatManager : NetworkBehaviour 
{
    public static TextChatManager Instance { get; private set; }

    public static Dictionary<ulong, string> PlayerNames = new Dictionary<ulong, string>();

    private HashSet<string> mutedPlayers = new HashSet<string>();
    private bool muteAll = false;

    [SerializeField] private GameObject notificationsManager;
    public GameObject playerHUD;

    [Header("Things the player can Hide")]
    public GameObject versionDisplay;
    public GameObject nameplates;
    public GameObject chatCanvas;

    [Header("UI States")]
    public bool isNameplateVisible { get; private set; } = true;

    public event Action<bool> OnNameplateVisibilityChanged;

    [Space(5)]
    [Header("Chat Settings")]
    [SerializeField][Range(50, 200)] private int maxMessageLength = 200;
    // Why: tuning value. Normal typing never hits it; a flooding client does.
    [SerializeField] private float minSecondsBetweenMessages = 0.75f;
    private readonly Dictionary<PlayerID, float> lastMessageTime = new Dictionary<PlayerID, float>();

    private void Awake()
    {
        notificationsManager.SetActive(false);

        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    private void OnEnable()
    {
        SessionEvents.OnPlayerJoined += HandlePlayerJoined;
        SessionEvents.OnPlayerLeft += HandlePlayerLeft;
    }

    private void OnDisable()
    {
        SessionEvents.OnPlayerJoined -= HandlePlayerJoined;
        SessionEvents.OnPlayerLeft -= HandlePlayerLeft;
    }

    public void ToggleNameplateVisibility()
    {
        isNameplateVisible = !isNameplateVisible;
        OnNameplateVisibilityChanged?.Invoke(isNameplateVisible);
    }

    /// <summary>
    /// Handles the event when a player joins the session by broadcasting a system message to all connected users.
    /// </summary>
    /// <param name="steamID">The unique Steam identifier of the player who joined.</param>
    /// <param name="displayName">The display name of the player who joined the session.</param>
    private void HandlePlayerJoined(ulong steamID, string displayName)
    {
        if(!PlayerNames.ContainsKey(steamID))
        {
            PlayerNames.Add(steamID, displayName);
        }
        else
        {
            PlayerNames[steamID] = displayName;
        }

        if(!isServer) return;

        // Why: Steam names are player-controlled text, like chat messages (see ChatSanitizer).
        BroadcastSystemMessage($"Player <b>{ChatSanitizer.EscapeRichText(displayName)}</b> has joined the session.");
    }

    /// <summary>
    /// Handles the event when a player leaves the session and broadcasts a system message to all connected users.
    /// </summary>
    /// <remarks>This method should be called only on the server. If the player's display name cannot be
    /// determined, a default name is used and a warning is logged.</remarks>
    /// <param name="steamID">The unique Steam identifier of the player who has left the session.</param>
    /// <param name="reason">The reason for the player's departure, as provided by the session or system.</param>
    private void HandlePlayerLeft(ulong steamID, string reason)
    {
        if(!isServer) return;

        string displayName = "John Anomaly";

        if(PlayerNames.TryGetValue(steamID, out string name))
        {
            displayName = name;
            PlayerNames.Remove(steamID);
        }

        SessionData currentSession = SessionManager.Instance.CurrentSession;

        if (isServer)
        {
            // Why: Steam names are player-controlled text, like chat messages (see ChatSanitizer).
            BroadcastSystemMessage($"Player <b>{ChatSanitizer.EscapeRichText(displayName)}</b> has left the session.");
        }
    }

    /// <summary>
    /// Sends a chat message from the calling player to all connected clients.
    /// </summary>
    /// <remarks>Runs on the server. The sender is the player PurrNet puts in RPCInfo; a sender who is
    /// not in the session is ignored and a warning is logged. The message is cut to maxMessageLength,
    /// and the message and the sender's name are escaped (ChatSanitizer). A player who sends again
    /// within minSecondsBetweenMessages gets an error back instead. This method can be called by any
    /// client, regardless of ownership.</remarks>
    /// <param name="message">The text of the chat message to send. Empty or whitespace-only messages are ignored.</param>
    /// <param name="info">Filled in by PurrNet with the sender. Callers leave it out.</param>
    [ServerRpc(requireOwnership: false)]
    public void SendChatMessage(StringUTF8 message, RPCInfo info = default)
    {
        // Why: the chat RPCs take StringUTF8, not string. PurrNet sends a string with 1 byte per
        // character, which broke Greek text and could turn a name's U+013C into '<' after escaping.
        string text = message;
        if (string.IsNullOrWhiteSpace(text)) return;

        SessionData currentSession = SessionManager.Instance.CurrentSession;
        if (currentSession == null) return;

        // Why: the sender comes from RPCInfo, never from a parameter. With the old senderSteamID
        // argument a client could speak as any other player.
        if (!TryGetSessionPlayer(currentSession, info.sender, out PlayerSessionInfo senderInfo)) return;

        if (IsRateLimited(info.sender))
        {
            SendWhisperError(info.sender, "You are sending messages too fast.");
            return;
        }

        // Why: cut before escaping, so the limit counts what the player typed and never splits an escape.
        if (text.Length > maxMessageLength)
        {
            text = text.Substring(0, maxMessageLength);
        }

        // Why: escape on the server, before the text reaches any client (see ChatSanitizer).
        string hexColor = PlayerColour.GetHex(senderInfo.ColorIndex);
        string displayName = $"<color={hexColor}>{ChatSanitizer.EscapeRichText(senderInfo.DisplayName)}</color>";

        RPCMessage(displayName, ChatSanitizer.EscapeRichText(text));
    }

    /// <summary>
    /// Finds the session player behind a PurrNet PlayerID. Server only.
    /// </summary>
    public enum WhisperLookup { Found, NotFound, Self, Ambiguous }

    // Why: the first player whose name merely contained the target won, so "Nick" could reach
    // "Nickolas". Prefer an exact name (ignoring case), then a single partial match; with two
    // candidates ask for the full name instead of guessing. Static so it can be checked without a scene.
    public static WhisperLookup FindWhisperTarget(List<PlayerSessionInfo> players, string target, ulong senderSteamID, out PlayerSessionInfo match)
    {
        WhisperLookup exact = LookupWhisperTarget(players, target, senderSteamID, exactName: true, out match);
        if (exact != WhisperLookup.NotFound) return exact;

        return LookupWhisperTarget(players, target, senderSteamID, exactName: false, out match);
    }

    private static WhisperLookup LookupWhisperTarget(List<PlayerSessionInfo> players, string target, ulong senderSteamID, bool exactName, out PlayerSessionInfo match)
    {
        match = default;
        if (players == null || string.IsNullOrWhiteSpace(target)) return WhisperLookup.NotFound;

        int others = 0;
        bool senderMatches = false;

        foreach (PlayerSessionInfo player in players)
        {
            string name = player.DisplayName ?? "";
            bool hit = exactName
                ? string.Equals(name, target, StringComparison.OrdinalIgnoreCase)
                : name.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0;

            if (!hit) continue;

            if (player.SteamID == senderSteamID)
            {
                senderMatches = true;
                continue;
            }

            match = player;
            others++;
        }

        if (others == 1) return WhisperLookup.Found;
        if (others > 1) return WhisperLookup.Ambiguous;
        return senderMatches ? WhisperLookup.Self : WhisperLookup.NotFound;
    }

    private bool TryGetSessionPlayer(SessionData session, PlayerID playerID, out PlayerSessionInfo playerInfo)
    {
        playerInfo = default;

        if (SessionManager.Instance.TryGetSteamIDForPlayer(playerID, out ulong steamID))
        {
            PlayerSessionInfo? found = session.GetPlayer(steamID);
            if (found.HasValue)
            {
                playerInfo = found.Value;
                return true;
            }
        }

        Debug.LogWarning($"[ChatManager] Received chat from PlayerID {playerID}, who is not in the session.");
        return false;
    }

    // Why: nothing stopped one client from flooding every chat and the host's upload.
    // Checked on the server, per sender. realtimeSinceStartup ignores timeScale.
    private bool IsRateLimited(PlayerID sender)
    {
        float now = Time.realtimeSinceStartup;
        if (lastMessageTime.TryGetValue(sender, out float last) && now - last < minSecondsBetweenMessages)
        {
            return true;
        }

        lastMessageTime[sender] = now;
        return false;
    }

    [ObserversRpc(bufferLast: false)] //Save last RPC message to be broadcasted to the next player that joins the room //TODO: MAKE BUFFER TRUE FOR CLIENT SYSTEM NOTIFS
    // Why: StringUTF8 for the same reason as in SendChatMessage.
    private void RPCMessage(StringUTF8 displayName, StringUTF8 message)
    {
        if (muteAll) return;

        // Why: the name arrives coloured and escaped (ChatSanitizer), while /mute stores the plain
        // name the player typed. Undo both before comparing.
        string cleanName = ChatSanitizer.ToPlainText(displayName).ToLower().Trim();

        if (mutedPlayers.Contains(cleanName)) return;

        if (cleanName == "system")
        {
            if (ChatUI.Instance != null) ChatUI.Instance.ReceiveMessage(displayName, message);
            return;
        }

        if (ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage(displayName, message);
        }
    }

    private void BroadcastSystemMessage(string message)
    {
        if(!isServer) return; //Only the server can send system messages

        string systemName = "<color=#FFD700>System</color>";

        RPCMessage(systemName, message);
    }

    /// <summary>
    /// Sets the mute status for a specific player or for all players.
    /// </summary>
    /// <remarks>If <paramref name="playerName"/> is "all", the mute status is applied globally to all
    /// players. Otherwise, the mute status is set for the specified player only.</remarks>
    /// <param name="playerName">The name of the player whose mute status is to be set. Specify "all" to set the mute status for all players. The
    /// comparison is case-insensitive and ignores leading or trailing whitespace.</param>
    /// <param name="muted">A value indicating whether the player or all players should be muted. Set to <see langword="true"/> to mute;
    /// otherwise, <see langword="false"/>.</param>
    public void SetMute(string playerName, bool muted)
    {
        string cleanName = playerName.ToLower().Trim();

        if (cleanName == "all")
        {
            muteAll = muted;
        }
        else
        {
            if (muted) mutedPlayers.Add(cleanName);
            else mutedPlayers.Remove(cleanName);
        }
    }

    /// <summary>
    /// Sends a private message from the calling player to the player named targetName: an exact name
    /// first (ignoring case), otherwise the only player whose name contains it.
    /// </summary>
    /// <remarks>Same rules as SendChatMessage: the sender comes from RPCInfo, the rate limit is shared and
    /// all text is escaped. An empty or unknown target gets an error back.</remarks>
    [ServerRpc(requireOwnership: false)]
    public void SendWhisper(StringUTF8 targetName, StringUTF8 message, RPCInfo info = default)
    {
        // Why: StringUTF8 for the same reason as in SendChatMessage.
        string target = targetName;
        string text = message;
        if (string.IsNullOrWhiteSpace(text)) return;

        SessionData currsession = SessionManager.Instance.CurrentSession;
        if (currsession == null) return;

        if (!TryGetSessionPlayer(currsession, info.sender, out PlayerSessionInfo senderInfo)) return;

        if (IsRateLimited(info.sender))
        {
            SendWhisperError(info.sender, "You are sending messages too fast.");
            return;
        }

        // Why: ChatUI sends "" when no player name matched, and Contains("") matched the first
        // player in the list, so the whisper went to the wrong person.
        if (string.IsNullOrWhiteSpace(target))
        {
            SendWhisperError(info.sender, "Player not found.");
            return;
        }

        if (text.Length > maxMessageLength)
        {
            text = text.Substring(0, maxMessageLength);
        }

        WhisperLookup lookup = FindWhisperTarget(currsession.Players, target, senderInfo.SteamID, out PlayerSessionInfo targetInfo);
        ulong targetSteamID = lookup == WhisperLookup.Found ? targetInfo.SteamID : 0;
        string actualTargetName = lookup == WhisperLookup.Found ? targetInfo.DisplayName : target;

        // Why: targetName is raw client text and is echoed back in the error messages.
        string safeTarget = ChatSanitizer.EscapeRichText(actualTargetName);

        if (lookup == WhisperLookup.Self)
        {
            SendWhisperError(info.sender, "You cannot whisper yourself. Try socializing with others, i think its time.");
            return;
        }

        if (lookup == WhisperLookup.Ambiguous)
        {
            SendWhisperError(info.sender, $"More than one player matches '{safeTarget}'. Type the full name.");
            return;
        }

        if (targetSteamID == 0)
        {
            SendWhisperError(info.sender, $"Player '{safeTarget}' not found.");
            return;
        }

        PlayerID? targetNetworkID = SessionManager.Instance.GetPlayerIDForSteam(targetSteamID);

        if (targetNetworkID.HasValue)
        {
            string safeMessage = ChatSanitizer.EscapeRichText(text);
            SendWhisperToClient(targetNetworkID.Value, ChatSanitizer.EscapeRichText(senderInfo.DisplayName), safeMessage);
            SendWhisperConfirmation(info.sender, safeTarget, safeMessage);
        }
        else
        {
            SendWhisperError(info.sender, $"Player '{safeTarget}' not found.");
        }
    }

    // Why: the three TargetRpcs take StringUTF8 for the same reason as SendChatMessage.
    [TargetRpc]
    private void SendWhisperToClient(PlayerID target, StringUTF8 senderName, StringUTF8 message)
    {
        if (ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage($"<color=purple>[Whisper from {senderName}]</color>", message);
        }
    }

    [TargetRpc]
    private void SendWhisperConfirmation(PlayerID target, StringUTF8 targetName, StringUTF8 message)
    {
        if (ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage($"<color=purple>[Whisper to {targetName}]</color>", message);
        }
    }

    [TargetRpc]
    private void SendWhisperError(PlayerID target, StringUTF8 errorMessage)
    {
        if(ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage($"<color=red>[System]</color>", errorMessage);
        }
    }

    // Why: the dev console's log alerts (icons and sounds) start hidden in Awake. The chat command
    // /iamadeveloper showed them on every machine through an RPC. It is gone; the local player's
    // console key now calls this, and only the Editor and Development Builds have the console.
    public void ShowConsoleNotifications()
    {
        if (!Debug.isDebugBuild || notificationsManager == null) return;
        notificationsManager.SetActive(true);
    }
}