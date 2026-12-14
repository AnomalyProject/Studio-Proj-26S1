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

        BroadcastSystemMessage($"Player <b>{displayName}</b> has joined the session.");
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
            BroadcastSystemMessage($"Player <b>{displayName}</b> has left the session.");
        }
    }

    /// <summary>
    /// Sends a chat message from the specified sender to all connected clients on the server.
    /// </summary>
    /// <remarks>If the sender's SteamID does not correspond to a known player in the current session, the
    /// message is not sent and a warning is logged. This method can be called by any client, regardless of
    /// ownership.</remarks>
    /// <param name="message">The text of the chat message to send. Leading and trailing whitespace is ignored. If the message exceeds the
    /// maximum allowed length, it is truncated.</param>
    /// <param name="senderSteamID">The SteamID of the player sending the message. Used to identify the sender and display their name and color in
    /// the chat.</param>

    [ServerRpc (requireOwnership: false)] 
    public void SendChatMessage(string message, ulong senderSteamID)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        
        if (message.Length > maxMessageLength)
        {
            message = message.Substring(0, maxMessageLength); 
        }

        string displayName = "John Anomaly";

        SessionData currentSession = SessionManager.Instance.CurrentSession; 
        
        if (currentSession != null)
        {
            PlayerSessionInfo? playerInfo = currentSession.GetPlayer(senderSteamID);
            if (playerInfo.HasValue)
            {
                displayName = playerInfo.Value.DisplayName;
                string hexColor = PlayerColour.GetHex(playerInfo.Value.ColorIndex);
                displayName = $"<color={hexColor}>{displayName}</color>";
            }
            else
            {
                Debug.LogWarning($"[ChatManager] Received message from unknown SteamID: {senderSteamID}");
                return;
            }
        }
        
        RPCMessage(displayName, message);
    }
    
    [ObserversRpc(bufferLast: false)] //Save last RPC message to be broadcasted to the next player that joins the room //TODO: MAKE BUFFER TRUE FOR CLIENT SYSTEM NOTIFS
    private void RPCMessage(string displayName, string message)
    {
        if (muteAll) return;

        string cleanName = System.Text.RegularExpressions.Regex.Replace(displayName, "<.*?>", string.Empty).ToLower().Trim();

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

    [ServerRpc(requireOwnership: false)]
    public void SendWhisper(string targetName, string message, ulong senderSteamID, RPCInfo info = default)
    {
        ulong targetSteamID = 0;
        string actualTargetName = targetName;
        string senderName = "Unknown";

        SessionData currsession = SessionManager.Instance.CurrentSession;

        if(currsession != null)
        {

            var senderInfo = currsession.GetPlayer(senderSteamID);
            if (senderInfo.HasValue) senderName = senderInfo.Value.DisplayName;


            foreach (var player in currsession.Players)
            {
                if (player.DisplayName.Contains(targetName, StringComparison.OrdinalIgnoreCase))
                {
                    targetSteamID = player.SteamID;
                    actualTargetName = player.DisplayName;
                    break;
                }
            }
        }

        if(targetSteamID == 0)
        {
            SendWhisperError(info.sender, $"Player '{targetName}' not found.");
            return;
        }

        if (targetSteamID == senderSteamID)
        {
            SendWhisperError(info.sender, "You cannot whisper yourself. Try socializing with others, i think its time.");
            return;
        }

        PlayerID? targetNetworkID = SessionManager.Instance.GetPlayerIDForSteam(targetSteamID);

        if(targetNetworkID.HasValue)
        {
            SendWhisperToClient(targetNetworkID.Value, senderName, message);
            SendWhisperConfirmation(info.sender, actualTargetName, message);
        }
        else
        {
            SendWhisperError(info.sender, $"Player '{targetName}' not found.");
        }
    }

    [TargetRpc]
    private void SendWhisperToClient(PlayerID target, string senderName, string message)
    {
        if (ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage($"<color=purple>[Whisper from {senderName}]</color>", message);
        }
    }

    [TargetRpc]
    private void SendWhisperConfirmation(PlayerID target, string targetName, string message)
    {
        if (ChatUI.Instance != null)
        {
            ChatUI.Instance.ReceiveMessage($"<color=purple>[Whisper to {targetName}]</color>", message);
        }
    }

    [TargetRpc]
    private void SendWhisperError(PlayerID target, string errorMessage)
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