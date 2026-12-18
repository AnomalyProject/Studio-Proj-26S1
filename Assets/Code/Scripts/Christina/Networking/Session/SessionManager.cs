using System.Collections;
using System;
using System.Collections.Generic;
using UnityEngine;
using PurrNet;
using PurrNet.Modules;

/// <summary>
/// Handles the network-facing side of sessions: RPCs, authority checks, broadcasts,
/// and syncing clients.
/// Session data and gameplay logic are delegated to smaller services, like:
/// - SessionStateStore manages SessionData.
/// - SessionPlayerRegistry maps PlayerIDs to SteamIDs.
/// - SessionIdentityService resolves player identities and cleans display names.
/// - SessionPlayerCoordinator handles join, leave, disconnect, and host registration.
/// - SessionLobbyCoordinator handles ready state and elevator enter/exit.
/// - SessionFlowCoordinator handles match start and return-to-lobby flow.
///
/// Rules:
/// - Clients request changes through ServerRpcs and then the host validates and applies them.
/// - RPC-dependent authority checks stay here.
/// - Coordinators return SessionCommandResult. This class broadcasts results or errors.
/// - GameStateManager is still the authority for game state.
/// </summary>
public class SessionManager : NetworkBehaviour, IPlayerEvents
{
    #region Fields, Properties, and Events
    
    [SerializeField] private float reconnectTimeoutSeconds = 60f;
    [SerializeField] private LevelCatalog levelCatalog;
    
    public float ReconnectTimeoutSeconds => reconnectTimeoutSeconds;

    // --- FIELDS
    private SessionPlayerRegistry registry;
    private SessionStateStore sessionStore;
    private SessionIdentityService identityService;
    private SessionPlayerCoordinator playerCoordinator;
    private SessionLobbyCoordinator lobbyCoordinator;
    private SessionFlowCoordinator flowCoordinator;
    private SessionSettingsService settingsService;
    private SessionKickVoteService kickVoteService;

    private Coroutine hostRegistrationCoroutine;
    private const float hostRegistrationTimeoutSeconds = 5f;

    private readonly Dictionary<ulong, Coroutine> reconnectRoutines = new Dictionary<ulong, Coroutine>();

    // --- PROPERTIES
    // Convenience check for whether this machine isn the host.
    public bool IsHost => NetworkManager.main != null && NetworkManager.main.isHost;

    // Read-only access for UI and external systems. 
    public SessionData CurrentSession => sessionStore.Current;

    private ClientSessionData latestClientSession;
    public ClientSessionData LatestClientSession => latestClientSession;


    // --- EVENTS
    // server-side event fired when a player is added to the session.
    // carries the PlayerID directly so spawn systems don't need reverse-lookups.
    public static event Action<PlayerID, ulong, string> OnServerPlayerAdded;
    public static event Action<PlayerID, ulong, string> OnServerPlayerRemoved;

    public static event Action OnServerSessionChanged;

    public ElevatorLobbyState CurrentElevatorState => sessionStore.HasSession ? sessionStore.Current.ElevatorState : ElevatorLobbyState.Open;

    // Singleton instance. Accessible globally so RPCs can be called from UI.
    public static SessionManager Instance { get; private set; }

    #endregion

    #region Lifecycle
    /// <summary>
    /// Singleton setup. If a duplicate SessionManager exists, destroy it.
    /// </summary>
    private void Awake()
    {
        // a simple check to see if SessionManager exist or is it "me" and if yes, destroy it
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        registry = new SessionPlayerRegistry();
        sessionStore = new SessionStateStore();
        identityService = new SessionIdentityService();
        playerCoordinator = new SessionPlayerCoordinator(sessionStore, registry, identityService);
        lobbyCoordinator = new SessionLobbyCoordinator(sessionStore, registry);
        flowCoordinator = new SessionFlowCoordinator(sessionStore);
        settingsService = new SessionSettingsService(sessionStore);
        kickVoteService = new SessionKickVoteService(sessionStore, registry);
    }

    private void Update()
    {
        if (!isServer || kickVoteService == null) return;

        if (kickVoteService.Tick(Time.realtimeSinceStartup, out ClientKickVoteData data, out KickVoteOutcome outcome))
        {
            OnKickVoteUpdated_Client(data);

            HandleKickVoteOutcome(outcome, 0);
        }
    }

    /// <summary>
    /// Called by PurrNet when this NetworkBehaviour is spawned on the network.
    /// The server creates the session immediately and then clients just log their connection.
    /// DontDestroyOnLoad ensures the session survives scene transitions (e.g., lobby to gameplay).
    /// </summary>
    protected override void OnSpawned(bool asServer)
    {
        if (asServer)
        {
            Debug.Log("[SessionManager] Server started, I am the host.");
            CreateSession();

            if (registry.PendingHostConnection.HasValue && registry.Count == 0)
            {
                RegisterHostPlayer(registry.PendingHostConnection.Value, "pending OnPlayerConnected");
                registry.PendingHostConnection = null;
            }
            else if (registry.Count == 0)
            {
                hostRegistrationCoroutine = StartCoroutine(WaitForLocalHostThenRegister());
            }
        }
        else
        {
            Debug.Log("[SessionManager] Client connected to host.");
        }
    }

    /// <summary>
    /// Cleanup when the NetworkBehaviour is despawned. Clears the session store and
    /// registry so HasSession reports false after respawn. Unsubscribes from
    /// GameStateManager to prevent stale event handlers.
    /// </summary>
    protected override void OnDespawned()
    {
        sessionStore.Clear();
        hostRegistrationCoroutine = null;
        latestClientSession = default;
        registry.Clear();
        kickVoteService.Clear();

        if (GameStateManager.Instance != null)
        {
            GameStateManager.Instance.OnStateChanged -= HandleStateChanged;
        }
    }

    /// <summary>
    /// Initializes a new SessionData with default settings and transitions to Lobby state.
    /// SessionData is created BEFORE the state transition to ensure it exists if anything
    /// during the transition tries to read it. The host is NOT added here. That happens
    /// in OnPlayerConnected via SessionPlayerCoordinator.RegisterHost.
    /// </summary>
    private void CreateSession()
    {
        Debug.Log("[SessionManager] Creating new session...");

        LocalHostIdentity hostIdentity = identityService.ResolveLocalHost();

        SessionData session = sessionStore.CreateSession(hostIdentity.SteamID);
        ApplyDefaultLevelSelection(session);

        GameStateManager.Instance.OnStateChanged += HandleStateChanged;

        Debug.Log("[SessionManager] Session created.");
    }

    #endregion

    #region Host and Player Connection Handling
    /// <summary>
    ///  Registers the first connected player as the host and broadcasts them to the session.
    /// </summary>
    /// <param name="playerID"></param>
    /// <param name="source"></param>
    private void RegisterHostPlayer(PlayerID playerID, string source)
    {
        if (registry.Count != 0) return;

        if (playerID.isServer)
        {
            Debug.LogError($"[SessionManager] Refusing to register host with invalid PlayerID {playerID} from {source}.");
            return;
        }

        LocalHostIdentity host = playerCoordinator.RegisterHost(playerID);
        BroadcastPlayerJoined(playerID, host.SteamID, host.DisplayName, isHost: true);
        Debug.Log($"[SessionManager] Host registered as first player in {source}. PlayerID={playerID}");
    }
    
    /// <summary>
    /// Returns true when the given network player is the registered session host.
    /// Use this for ServerRpc authority checks, because ServerRpc code runs on the host machine
    /// even when the request was sent by a non-host client.
    /// </summary>
    public bool IsPlayerHost(PlayerID playerID)
    {
        return registry != null && registry.IsHost(playerID);
    }

    /// <summary>
    /// Waits briefly for the local networking player to become available, then
    /// registers it as the host if no host-player mappins has already been created.
    /// </summary>
    /// <returns></returns>
    private IEnumerator WaitForLocalHostThenRegister()
    {
        float deadline = Time.realtimeSinceStartup + hostRegistrationTimeoutSeconds;

        while (Time.realtimeSinceStartup < deadline)
        {
            if (registry.Count != 0)
            {
                hostRegistrationCoroutine = null;
                yield break;
            }

            if (NetworkManager.main != null && NetworkManager.main.isLocalPlayerReady)
            {
                PlayerID localId = NetworkManager.main.localPlayer;

                if (!localId.isServer)
                {
                    RegisterHostPlayer(localId, "WaitForLocalHostThenRegister");
                    hostRegistrationCoroutine = null;
                    yield break;
                }
            }

            yield return null;
        }

        Debug.LogError("[SessionManager] Timed out waiting for a valid local host PlayerID.");
        hostRegistrationCoroutine = null;
    }

    /// <summary>
    /// PurrNet IPlayerEvents callback. Fires automatically when any player connects.
    /// Only runs server-side (asServer check). Only auto-adds the FIRST player (the host)
    /// when the session exists but is empty. All other players must explicitly call RequestJoinSession.
    /// Host registration is delegated to SessionPlayerCoordinator, then SessionManager broadcasts the result.
    /// </summary>
    public void OnPlayerConnected(PlayerID playerID, bool isReconnect, bool asServer)
    {
        if (!asServer) return;

        Debug.Log($"[SessionManager] Player connected: PlayerID {playerID} (Reconnect: {isReconnect})");

        if (TryHandleReconnect(playerID, isReconnect)) return;

        if (registry.Count != 0) return;

        if (!sessionStore.HasSession)
        {
            registry.PendingHostConnection = playerID;
            Debug.Log("[SessionManager] Storing pending host connection until session exists.");
            return;
        }

        RegisterHostPlayer(playerID, "OnPlayerConnected");

        if (hostRegistrationCoroutine != null)
        {
            StopCoroutine(hostRegistrationCoroutine);
            hostRegistrationCoroutine = null;
        }

    }

    private bool TryHandleReconnect(PlayerID playerID, bool isReconnect)
    {
        if (!sessionStore.HasSession) return false;
        if (!identityService.TryResolveReconnectJoiner(playerID, out ulong steamID, out string displayName)) return false;

        if (!CurrentSession.IsPlayerWaitingToReconnect(steamID)) return false;

        if (!isReconnect)
        {
            Debug.LogWarning($"[SessionManager] SteamID {steamID} tried to reconnect with a new PurrNet PlayerID {playerID}. Rejecting reconnect.");
            return false;
        }

        SessionCommandResult result = playerCoordinator.TryReconnect(playerID, steamID);

        if (!result.Success)
        {
            Debug.LogWarning($"[SessionManager] Reconnect failed for {steamID}: {result.Message}");
            return false;
        }

        if (reconnectRoutines.ContainsKey(steamID))
        {
            StopCoroutine(reconnectRoutines[steamID]);
            reconnectRoutines.Remove(steamID);
        }

        SendReconnectApproved(playerID);
        SendSessionUpdate();
        SendSessionSnapshot(playerID, SessionSnapshotFactory.Build(CurrentSession));
        SendStateChangeToClient(playerID, GameStateManager.Instance.CurrentState);

        Debug.Log($"[SessionManager] Player reconnected: {displayName} ({steamID}) Reconnect flag: {isReconnect}");

        return true;
    }

    /// <summary>
    /// PurrNet IPlayerEvents callback. Fires automatically when any player disconnects.
    /// Only runs server-side. SessionPlayerCoordinator removes the player from session data,
    /// then SessionManager broadcasts the leave event and refreshed session state.
    /// </summary>
    public void OnPlayerDisconnected(PlayerID playerID, bool asServer)
    {
        if (!asServer) return;
        Debug.Log($"[SessionManager] Player Disconnected: PlayerID {playerID}");

        float reconnectDeadline = Time.realtimeSinceStartup + reconnectTimeoutSeconds;

        if (!playerCoordinator.TryMarkDisconnected(playerID, reconnectDeadline, out ulong steamID))
        {
            Debug.LogWarning($"[SessionManager] Disconnected PlayerID {playerID} was not in the session.");
            return;
        }

        SendSessionUpdate();
        
        HandleKickVotePlayerLeft(steamID);

        if (reconnectRoutines.ContainsKey(steamID))
        {
            StopCoroutine(reconnectRoutines[steamID]);
            reconnectRoutines.Remove(steamID);
        }

        reconnectRoutines[steamID] = StartCoroutine(ReconnectTimeoutRoutine(playerID, steamID, reconnectDeadline));
    }

    private IEnumerator ReconnectTimeoutRoutine(PlayerID oldPlayerID, ulong steamID, float reconnectDeadline)
    {
        while (Time.realtimeSinceStartup < reconnectDeadline) yield return null;

        reconnectRoutines.Remove(steamID);

        if (CurrentSession == null) yield break;

        if (!CurrentSession.IsPlayerWaitingToReconnect(steamID)) yield break;

        SessionCommandResult result = playerCoordinator.TryRemoveDisconnectedPlayer(steamID, oldPlayerID);

        if (!result.Success)
        {
            Debug.LogWarning($"[SessionManager] Failed to remove disconnected player {steamID}: {result.Message}");
            yield break;
        }

        BroadcastPlayerLeft(oldPlayerID, steamID, "Reconnect timeout expired.");
    }

    #endregion

    #region Session Management and Lobby State


    /// <summary>
    /// Given a Steam ID, returns the PurrNet PlayerID.
    /// </summary>
    public PlayerID? GetPlayerIDForSteam(ulong steamID)
    {
        return registry.FindPlayerIDForSteam(steamID);
    }

    /// <summary>
    /// Given a PurrNet PlayerID, returns the Steam ID the session registered for it. Server only.
    /// </summary>
    // Why: ServerRpcs must identify the sender from RPCInfo.sender, never from a SteamID the
    // client sends. On the server the registry maps each connected PlayerID to its SteamID.
    public bool TryGetSteamIDForPlayer(PlayerID playerID, out ulong steamID)
    {
        steamID = 0;
        return registry != null && registry.TryGetSteamID(playerID, out steamID);
    }

    /// <summary>
    /// Returns true when the elevator is allowed to start its closing sequence:
    /// session is live, game is in Lobby, elevator is Open, and every player
    /// inside the elevator is ready.
    /// </summary>
    public bool CanStartElevatorSequence()
    {
        return lobbyCoordinator.CanStartElevatorSequence();
    }

    /// <summary>
    ///  Updates the elevator lobby state on the server and broadcasts the refreshed session data.
    /// </summary>
    /// <param name="state"></param>
    public void SetElevatorState(ElevatorLobbyState state)
    {
        if (!isServer || !sessionStore.HasSession) return;

        SessionCommandResult result = lobbyCoordinator.TrySetElevatorState(state);
        if (!result.Success) return;

        SendSessionUpdate();
    }

    /// <summary>
    ///  Updates whether a player is inside the elevator and broadcasts the refreshed session data.
    /// </summary>
    /// <param name="playerID"></param>
    /// <param name="isInside"></param>
    public void SetPlayerInElevator(PlayerID playerID, bool isInside)
    {
        if (!isServer) return;

        SessionCommandResult result = lobbyCoordinator.TrySetPlayerInElevator(playerID, isInside);
        if (!result.Success) return;

        SendSessionUpdate();
    }

    #endregion

    #region Join, Leave, Ready Requests
    /// <summary>
    /// Client-to-server RPC: requests to join the active session.
    /// The identity service resolves and validates the sender's Steam identity,
    /// including Steam lobby membership and display-name sanitization.
    /// SessionPlayerCoordinator then validates session rules: session exists, not full,
    /// join is allowed in the current game state, player is not already registered,
    /// and the elevator has not started leaving.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    // Why: StringUTF8, because a plain string loses every char above U+00FF on the way, so a
    // lobby password with Greek letters never matched.
    public void RequestJoinSession(StringUTF8 passwordAttempt, RPCInfo info = default)
    {
        PlayerID sender = info.sender;
        
        // existing approved session members must be allowed to restore without re-entering the lobby password.
        if (TryRestoreExistingSession(sender)) return;

        string expected = SessionModeManager.Instance?.PendingLobbyPassword ?? "";
        
        if (!string.IsNullOrEmpty(expected) && (string)passwordAttempt != expected)
        {
            SendCommandErrorIfFailed(sender, SessionCommandResult.Failed(
                SessionErrorCode.InvalidState,
                "Incorrect lobby password."));
            // Why: a peer that fails the password check must not stay connected. While
            // connected it still receives game state and can send RPCs. The helper waits a
            // moment so the error message reaches the client before the connection closes.
            StartCoroutine(ForceDisconnectPlayerAfterKickNotice(sender));
            return;
        }

        if (!identityService.TryResolveJoiner(sender, out ulong steamID, out string displayName))
        {
            SendCommandErrorIfFailed(
                sender,
                SessionCommandResult.Failed(
                    SessionErrorCode.InvalidState,
                    "Could not verify Steam lobby identity."
                )
            );
            // Why: a peer whose Steam identity cannot be verified is not a player of this session.
            StartCoroutine(ForceDisconnectPlayerAfterKickNotice(sender));
            return;
        }

        if (kickVoteService.IsKickedFromSession(steamID))
        {
            SendCommandErrorIfFailed(
                sender,
                SessionCommandResult.Failed(
                    SessionErrorCode.InvalidState,
                    "You were removed from this session."
                )
            );
            // Why: a kicked player who connects again must be removed again, not left connected.
            StartCoroutine(ForceDisconnectPlayerAfterKickNotice(sender));
            return;
        }

        SessionCommandResult result = TryAcceptJoin(sender, steamID, displayName);

        if (SendCommandErrorIfFailed(sender, result))
        {
            // Why: a peer that was not accepted (for example, the session is full or the match
            // has started) has no reason to stay connected. Clients send RequestJoinSession only
            // once per connection (SteamSessionBridge, SessionReconnectService), so closing the
            // connection does not cut off a retry.
            StartCoroutine(ForceDisconnectPlayerAfterKickNotice(sender));
        }
    }

    private bool TryRestoreExistingSession(PlayerID sender)
    {
        if (!sessionStore.HasSession) return false;

        if (!identityService.TryResolveReconnectJoiner(sender, out ulong steamID, out string displayName)) return false;

        PlayerSessionInfo? existingPlayer = CurrentSession.GetPlayer(steamID);
        if (!existingPlayer.HasValue) return false;

        bool senderAlreadyRegistered = registry.TryGetSteamID(sender, out ulong registeredSteamID) && registeredSteamID == steamID;

        bool wasWaitingToReconnect = CurrentSession.IsPlayerWaitingToReconnect(steamID);

        if (!wasWaitingToReconnect && !senderAlreadyRegistered) return false;

        // Why: TryReconnect replaces the old PlayerID in the registry. Keep it, because after a
        // crash the client returns with a new PlayerID and the old one still owns the avatar.
        PlayerID? previousPlayerID = registry.FindPlayerIDForSteam(steamID);

        if (wasWaitingToReconnect)
        {
            SessionCommandResult reconnectResult = playerCoordinator.TryReconnect(sender, steamID);

            if (SendCommandErrorIfFailed(sender, reconnectResult)) return true;
        }
        else
        {
            CurrentSession.SetPlayerConnected(steamID, true, 0f);
        }

        if (reconnectRoutines.ContainsKey(steamID))
        {
            StopCoroutine(reconnectRoutines[steamID]);
            reconnectRoutines.Remove(steamID);
        }

        SendReconnectApproved(sender);
        SendSessionUpdate();
        SendSessionSnapshot(sender, SessionSnapshotFactory.Build(CurrentSession));
        SendStateChangeToClient(sender, GameStateManager.Instance.CurrentState);

        // Why: the old avatar belongs to a dead PlayerID, so the player had no body. SpawnManager
        // despawns it on Removed and spawns one owned by sender on Added. Not BroadcastPlayerLeft/
        // Joined: the player never left the session, so no chat messages.
        if (previousPlayerID.HasValue && previousPlayerID.Value != sender)
        {
            OnServerPlayerRemoved?.Invoke(previousPlayerID.Value, steamID, "Rejoined with a new connection.");
            OnServerPlayerAdded?.Invoke(sender, steamID, existingPlayer.Value.DisplayName);
        }

        Debug.Log($"[SessionManager] Session restored for {displayName} ({steamID}). Was waiting: {wasWaitingToReconnect}");

        return true;
    }

    /// <summary>
    /// Client-to-server RPC: requests to join using a supplied dev identity.
    /// Only allowed while SessionModeManager is in DevHost mode.
    /// The fake SteamID is validated locally, the display name is sanitized by
    /// the identity service, then SessionPlayerCoordinator applies the normal join rules.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestJoinDevSession(ulong fakeSteamID, string displayName, RPCInfo info = default)
    {
        PlayerID sender = info.sender;

        if (SessionModeManager.Instance == null || SessionModeManager.Instance.CurrentMode != SessionMode.DevHost)
        {
            SendCommandErrorIfFailed(sender, SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Dev joins are only allowed in Dev Host mode."));
            return;
        }

        if (fakeSteamID == 0)
        {
            SendCommandErrorIfFailed(sender, SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Dev SteamID was invalid."));
            return;
        }
        
        if (kickVoteService.IsKickedFromSession(fakeSteamID))
        {
            SendCommandErrorIfFailed(
                sender,
                SessionCommandResult.Failed(
                    SessionErrorCode.InvalidState,
                    "You were removed from this session."
                )
            );
            return;
        }

        SessionCommandResult result = TryAcceptJoin(sender, fakeSteamID, identityService.Sanitize(displayName));

        if (SendCommandErrorIfFailed(sender, result)) return;
    }

    /// <summary>
    /// Applies the validated join request and broadcasts the new player if the join succeeds.
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="steamID"></param>
    /// <param name="displayName"></param>
    /// <returns></returns>
    private SessionCommandResult TryAcceptJoin(PlayerID sender, ulong steamID, string displayName)
    {
        SessionCommandResult result = playerCoordinator.TryAcceptJoin(sender, steamID, displayName);
        if (!result.Success) return result;

        // success path, so do the broadcasts
        BroadcastPlayerJoined(sender, steamID, displayName, isHost: false);
        return result;
    }


    /// <summary>
    /// Client-to-server RPC: requests to voluntarily leave the session.
    /// SessionPlayerCoordinator validates and removes the player from session data,
    /// then SessionManager broadcasts the leave event and refreshed session state.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestLeaveSession(RPCInfo info = default)
    {
        PlayerID sender = info.sender;
        Debug.Log($"[SessionManager] PlayerID {sender} requested to leave the session.");

        SessionCommandResult result = TryLeaveSession(sender);

        if (SendCommandErrorIfFailed(sender, result)) return;

        Debug.Log($"[SessionManager] Leave approved for PlayerID: {sender}");
    }

    /// <summary>
    /// Client-to-server RPC: the sender's AFK prompt ran out in the lobby. Removes only the
    /// sender, only while the game is in the Lobby state, and never the host. The player is
    /// not banned and can join again.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestAfkRemoval(RPCInfo info = default)
    {
        PlayerID sender = info.sender;

        // Why: the team keeps the AFK kick for the lobby only. The client checks the state too,
        // but the state may have changed while the request was on its way.
        if (GameStateManager.Instance == null || GameStateManager.Instance.CurrentState != GameState.Lobby)
        {
            Debug.Log($"[SessionManager] AFK removal of PlayerID {sender} ignored: the game is not in the lobby.");
            return;
        }

        if (IsPlayerHost(sender))
        {
            Debug.LogWarning($"[SessionManager] AFK removal of PlayerID {sender} ignored: the host is never removed.");
            return;
        }

        SessionCommandResult result = TryLeaveSession(sender, "Removed for inactivity.");
        if (!result.Success)
        {
            Debug.LogWarning($"[SessionManager] AFK removal of PlayerID {sender} failed: {result.Message}");
            return;
        }

        // Why: the same exit as a vote kick, without the ban. The client goes back to the menu,
        // and the server closes the connection even if the client does not leave by itself.
        SendLocalPlayerKicked(sender, "You were removed from the lobby for inactivity.");
        StartCoroutine(ForceDisconnectPlayerAfterKickNotice(sender));

        Debug.Log($"[SessionManager] PlayerID {sender} removed from the lobby for inactivity.");
    }

    /// <summary>
    ///  Removes a player from the session if they are registered and broadcasts the leave result.
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="reason"></param>
    /// <returns></returns>
    private SessionCommandResult TryLeaveSession(PlayerID sender, string reason = "Player left voluntarily.")
    {
        if (!registry.TryGetSteamID(sender, out ulong steamID))
        {
            Debug.LogWarning($"[SessionManager] Request leave rejected: PlayerID {sender} not found in session.");
            return SessionCommandResult.Failed(SessionErrorCode.PlayerNotFound, "You are not in this session.");
        }

        SessionCommandResult result = playerCoordinator.TryLeaveSession(sender);
        if (!result.Success) return result;

        BroadcastPlayerLeft(sender, steamID, reason);
        HandleKickVotePlayerLeft(steamID);
        return result;
    }

    /// <summary>
    /// Client-to-server RPC: toggles the sender's ready state. Validates the player
    /// is in session and the game is in Lobby state. Uses FindIndex + copy-modify-replace
    /// because PlayerSessionInfo is a struct. Pulling it from the list gives a copy,
    /// so modifications must be written back to the list at the same index.
    /// Broadcasts a session update to all clients after toggling.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestToggleReady(RPCInfo info = default)
    {
        PlayerID sender = info.sender;
        Debug.Log($"[SessionManager] Toggle ready request from PlayerID: {sender}");

        SessionCommandResult result = TrySetPlayerReady(sender);

        if (SendCommandErrorIfFailed(sender, result)) return;
    }

    /// <summary>
    /// Toggles the player's ready state through the lobby coordinator and broadcasts the updated session.
    /// </summary>
    /// <param name="sender"></param>
    /// <returns></returns>
    private SessionCommandResult TrySetPlayerReady(PlayerID sender)
    {
        SessionCommandResult result = lobbyCoordinator.TrySetPlayerReady(sender);
        if (!result.Success) return result;

        SendSessionUpdate();
        Debug.Log($"[SessionManager] Ready set for PlayerID: {sender}");

        return result;
    }

    #endregion

    #region Match Flow
    /// <summary>
    /// Client-to-server request for returning from gameplay to the lobby.
    /// Validates that the requester is allowed to trigger the transition, resets lobby data
    /// such as player ready states and elevator state, then asks SessionModeManager to load the lobby
    /// scene for the whole session.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestReturnToLobby(RPCInfo info = default)
    {
        PlayerID sender = info.sender;

        SessionCommandResult result = TryReturnToLobby(sender);

        if (SendCommandErrorIfFailed(sender, result)) return;
    }

    /// <summary>
    /// Validates that the sender is the host, then returns the session to the lobby state.
    /// </summary>
    /// <param name="sender"></param>
    /// <returns></returns>
    private SessionCommandResult TryReturnToLobby(PlayerID sender)
    {
        if (!registry.IsHost(sender)) return SessionCommandResult.Failed(SessionErrorCode.NotHost, "Only the host can return to lobby.");

        SessionCommandResult result = flowCoordinator.TryReturnToLobby();
        if (result.Success) SendSessionUpdate();
        return result;
    }

    /// <summary>
    /// Client-to-server RPC: host requests to start the match. Three validations:
    /// 1. Sender is the host (authority check via SessionPlayerRegistry)
    /// 2. Game is in Lobby state (can't  twice)
    /// 3. All players are ready (SessionData.AllPlayersReady)
    /// Only after all three pass does the state transition to Loading.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestStartMatch(RPCInfo info = default)
    {
        PlayerID sender = info.sender;
        Debug.Log($"[SessionManager] Start match request from PlayerID: {sender}");

        SessionCommandResult result = TryStartMatchCommand(sender);

        if (SendCommandErrorIfFailed(sender, result)) return;
    }

    /// <summary>
    /// Validates host authority, session state, and player readiness before starting the match.
    /// </summary>
    /// <param name="sender"></param>
    /// <returns></returns>
    private SessionCommandResult TryStartMatchCommand(PlayerID sender)
    {
        if (!registry.IsHost(sender))
            return SessionCommandResult.Failed(SessionErrorCode.NotHost, "Only the host can start the game.");

        if (!sessionStore.HasSession)
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "No active session.");

        if (!sessionStore.Current.AllPlayersReady)
            return SessionCommandResult.Failed(SessionErrorCode.PlayersNotReady, "Not all players are ready.");

        return flowCoordinator.TryStartMatch();
    }

    /// <summary>
    /// Starts the match directly from server-side code and returns whether the transition succeeded.
    /// </summary>
    /// <returns></returns>
    public bool TryStartMatchFromServer()
    {
        if (!isServer) return false;

        SessionCommandResult result = flowCoordinator.TryStartMatch();
        if (!result.Success) Debug.LogWarning($"[SessionManager] Start match failed: {result.ErrorCode} - {result.Message}");

        return result.Success;
    }
    #endregion

    #region Settings
    /// <summary>
    /// Client-to-server RPC: host requests to change session settings. Host-only.
    /// First-class fields (MapName, GameMode, MaxPlayers) are set directly on SessionData.
    /// Everything else goes through SetCustomProperty for game-specific settings.
    /// Resets all ready states after any change. Players agreed to the previous settings,
    /// so they must re-confirm after a change. Broadcasts update to all clients.
    /// </summary>
    [ServerRpc(requireOwnership: false)]
    public void RequestUpdateSettings(string key, string value, RPCInfo info = default)
    {
        PlayerID sender = info.sender;
        Debug.Log($"[SessionManager] Update settings request from PlayerID: {sender}");

        SessionCommandResult result = TryUpdateSettings(sender, key, value);

        if (SendCommandErrorIfFailed(sender, result)) return;
    }

    /// <summary>
    /// Validates host authority, parses the requested setting, applies it, and broadcasts the update.
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="key"></param>
    /// <param name="value"></param>
    /// <returns></returns>
    private SessionCommandResult TryUpdateSettings(PlayerID sender, string key, string value)
    {
        if (!registry.IsHost(sender))
            return SessionCommandResult.Failed(SessionErrorCode.NotHost, "Only the host can update the game settings.");

        SessionSettingsUpdate update;
        SessionCommandResult parseError;
        if (!TryParseSettingsUpdate(key, value, out update, out parseError))
            return parseError;

        SessionSettingsResult result = settingsService.TryApply(update);
        if (!result.Success)
            return SessionCommandResult.Failed(result.ErrorCode, result.Message);

        if (result.ShouldResetReadyStates)
            sessionStore.Current.RefreshReadyStates();

        SendSessionUpdate();
        Debug.Log("[SessionManager] Settings updated.");
        return SessionCommandResult.Succeeded();
    }

    /// <summary>
    /// Converts a string key and value into a typed session settings update.
    /// </summary>
    /// <param name="key"></param>
    /// <param name="value"></param>
    /// <param name="update"></param>
    /// <param name="error"></param>
    /// <returns></returns>
    private bool TryParseSettingsUpdate(string key, string value, out SessionSettingsUpdate update, out SessionCommandResult error)
    {
        update = new SessionSettingsUpdate();
        error = SessionCommandResult.Succeeded();

        switch (key)
        {
            case "MapName":
                update.Field = SessionSettingsField.MapName;
                update.MapName = value;
                return true;

            case "GameMode":
                update.Field = SessionSettingsField.GameMode;
                update.GameMode = value;
                return true;

            case "MaxPlayers":
                int parsed;
                if (!int.TryParse(value, out parsed))
                {
                    error = SessionCommandResult.Failed(SessionErrorCode.Unknown, "Max players value was invalid.");
                    return false;
                }
                update.Field = SessionSettingsField.MaxPlayers;
                update.MaxPlayers = parsed;
                return true;

            case "LobbyVisibility":
                if (value != "Friends Only" && value != "Public")
                {
                    error = SessionCommandResult.Failed(SessionErrorCode.Unknown, "Lobby visibility value was invalid.");
                    return false;
                }
                update.Field = SessionSettingsField.LobbyVisibility;
                update.Visibility = value == "Public" ? LobbyVisibility.Public : LobbyVisibility.FriendsOnly;
                return true;

            default:
                update.Field = SessionSettingsField.Custom;
                update.CustomKey = key;
                update.CustomValue = value;
                return true;
        }
    }
    
    [ServerRpc(requireOwnership: false)]
    public void RequestSelectLevel(string levelID, RPCInfo info = default)
    {
        SelectLevelFromServer(levelID, info.sender);
    }
    
    public void SelectLevelFromServer(string levelID, PlayerID sender)
    {
        if (!isServer) return;

        SessionCommandResult result = TrySelectLevel(sender, levelID);

        if (SendCommandErrorIfFailed(sender, result)) return;
    }
    

    private SessionCommandResult TrySelectLevel(PlayerID sender, string levelID)
    {
        if (!registry.IsHost(sender))
            return SessionCommandResult.Failed(SessionErrorCode.NotHost, "Only the host can select the level.");

        if (!sessionStore.HasSession)
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "No active session.");

        if (GameStateManager.Instance.CurrentState != GameState.Lobby)
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Level can only be changed in the lobby.");

        if (sessionStore.Current.ElevatorState != ElevatorLobbyState.Open)
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Level cannot be changed while the elevator is leaving.");

        if (levelCatalog == null)
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Level catalog is missing.");

        if (!levelCatalog.TryGetById(levelID, out LevelDefinition level))
            return SessionCommandResult.Failed(SessionErrorCode.InvalidState, "Selected level is not valid.");

        ApplyLevelSelection(sessionStore.Current, level);
        sessionStore.Current.RefreshReadyStates();

        SendSessionUpdate();

        return SessionCommandResult.Succeeded();
    }
    
    private void ApplyDefaultLevelSelection(SessionData session)
    {
        if (levelCatalog == null) return;
        if (!levelCatalog.TryGetDefault(out LevelDefinition level)) return;

        ApplyLevelSelection(session, level);
    }

    private void ApplyLevelSelection(SessionData session, LevelDefinition level)
    {
        session.SelectedLevelId = level.Id;
        session.SelectedLevelMapIndex  = level.MapIndex;
        session.MapName = level.DisplayName;
    }

    #endregion

    #region Broadcasts and Client Sync

    /// <summary>
    /// Broadcasts the current session snapshot to clients and notifies server listeners that the session changed.
    /// </summary>
    private void SendSessionUpdate()
    {
        OnSessionUpdated_Client(SessionSnapshotFactory.Build(CurrentSession));
        OnServerSessionChanged?.Invoke();
    }

    /// <summary>
    ///  Notifies clients and server systems that a player joined, then syncs state for non-host players.
    /// </summary>
    /// <param name="playerID"></param>
    /// <param name="steamID"></param>
    /// <param name="displayName"></param>
    /// <param name="isHost"></param>
    private void BroadcastPlayerJoined(PlayerID playerID, ulong steamID, string displayName, bool isHost)
    {
        OnPlayerJoined_Client(steamID, displayName);
        SendSessionUpdate();
        OnServerPlayerAdded?.Invoke(playerID, steamID, displayName);

        if (!isHost)
        {
            SendSessionSnapshot(playerID, SessionSnapshotFactory.Build(sessionStore.Current));
            SendStateChangeToClient(playerID, GameStateManager.Instance.CurrentState);
        }
    }

    /// <summary>
    /// Notifies clients and server systems that a player left, then broadcasts the updated session state.
    /// </summary>
    /// <param name="playerID"></param>
    /// <param name="steamID"></param>
    /// <param name="reason"></param>
    private void BroadcastPlayerLeft(PlayerID playerID, ulong steamID, string reason)
    {
        OnPlayerLeft_Client(steamID, reason);
        SendSessionUpdate();
        OnServerPlayerRemoved?.Invoke(playerID, steamID, reason);
    }

    /// <summary>
    /// Server-to-all-clients broadcast: notifies every client that a player joined.
    /// This is the ONLY path that fires the PlayerJoined event. The server doesnt
    /// invoke SessionEvents directly, avoiding double-invocation on the host
    /// (since the host is also a client and receives ObserversRpcs).
    /// </summary>
    [ObserversRpc]
    private void OnPlayerJoined_Client(ulong steamID, StringUTF8 displayName)
    {
        SessionEvents.InvokePlayerJoined(steamID, displayName);
        Debug.Log($"[SessionManager] [Client] Player joined: {displayName} (SteamID: {steamID})");
    }

    /// <summary>
    /// Server-to-all-clients broadcast: notifies every client that a player left.
    /// Same single-path pattern as OnPlayerJoined_Client. Events fire only through
    /// this RPC to prevent the host from receiving them twice.
    /// </summary>
    [ObserversRpc]
    private void OnPlayerLeft_Client(ulong steamID, string reason)
    {
        SessionEvents.InvokePlayerLeft(steamID, reason);
        Debug.Log($"[SessionManager] [Client] Player left: SteamID {steamID} (Reason: {reason})");
    }

    // Why: the host used to stop the server without a word, so clients saw a plain drop and sat
    // on "Reconnecting" for the whole reconnect timeout (30 s). Server only: the network rules
    // do not let clients send ObserversRpcs.
    public void NotifySessionEnding()
    {
        if (!isServer || !isSpawned) return;
        OnSessionEnding_Client();
    }

    // Why: the host receives its own ObserversRpcs too, and it is already tearing down.
    [ObserversRpc]
    private void OnSessionEnding_Client()
    {
        if (isServer) return;

        Debug.Log("[SessionManager] [Client] The host is ending the session.");
        if (SessionModeManager.Instance != null) SessionModeManager.Instance.HandleHostLeft();
    }

    /// <summary>
    /// Server-to-all-clients broadcast: notifies clients that session data changed
    /// (ready state toggled, settings updated). Clients
    /// only know something changed, not what. Will carry serialized SessionData once
    /// serialization issues (DateTime, Dictionary) with PurrNet are resolved. Needs research.
    /// </summary>
    [ObserversRpc]
    private void OnSessionUpdated_Client(ClientSessionData clientData)
    {
        latestClientSession = clientData;
        SessionEvents.InvokeSessionDataChanged();
        Debug.Log($"[SessionManager] [Client] Session Data Changed.");
    }

    /// <summary>
    /// Callback for GameStateManager.OnStateChanged. When the game state changes on the server,
    /// this forwards the new state to every connected player individually via TargetRpc.
    /// Note: the first transition (Menu -> Lobby) fires before any players are in the map,
    /// so it effectively does nothing. This is a known edge case for future review.
    /// </summary>
    private void HandleStateChanged(GameState currentState, GameState nextState)
    {
        // note: the menu->lobby transition fires here before any clients are connected, so the loop body excecutes zero times.
        // This is expected. The host doesn't need to send itseld a state change and no clients exist yet during initial
        // host startup. Late-joining clients receive the current state via SendStateChangeToClient after a successful join.
        foreach (PlayerID id in registry.AllPlayerIDs())
        {
            SendStateChangeToClient(id, nextState);
        }
    }

    /// <summary>
    /// Server-to-one-client RPC: tells a specific client to transition to a new game state.
    /// Guards against redundant transitions. If the client is already in the target state,
    /// it does nothing. Used both for state sync during gameplay and for late-joining clients
    /// who need to catch up to the current state on join.
    /// </summary>
    [TargetRpc]
    private void SendStateChangeToClient(PlayerID target, GameState stateToTransition)
    {
        if (GameStateManager.Instance.CurrentState == stateToTransition) return;
        GameStateManager.Instance.RequestStateChange(stateToTransition);
    }

    /// <summary>
    /// Sends the current session snapshot to one client and notifies local UI listeners.
    /// </summary>
    /// <param name="target"></param>
    /// <param name="clientData"></param>
    [TargetRpc]
    private void SendSessionSnapshot(PlayerID target, ClientSessionData clientData)
    {
        latestClientSession = clientData;
        SessionEvents.InvokeSessionDataChanged();
        SessionEvents.InvokeLocalSessionReady();
        Debug.Log("[SessionManager] [Client] Received initial session snapshot.");
    }

    [TargetRpc]
    private void SendReconnectApproved(PlayerID target)
    {
        SessionEvents.InvokeReconnectApproved();
        Debug.Log("[SessionManager] [Client] Reconnect approved.");
    }

    #endregion

    #region Kick 

    [ServerRpc(requireOwnership: false)]
    public void RequestStartKickVote(ulong targetSteamID, SessionKickReason reason, RPCInfo info = default)
    {
        PlayerID sender = info.sender;

        SessionCommandResult result = kickVoteService.TryStartVote(
            sender,
            targetSteamID,
            reason,
            Time.realtimeSinceStartup,
            out ClientKickVoteData data
        );

        if (SendCommandErrorIfFailed(sender, result)) return;

        OnKickVoteUpdated_Client(data);
    }

    [ServerRpc(requireOwnership: false)]
    public void RequestCastKickVote(bool voteYes, RPCInfo info = default)
    {
        PlayerID sender = info.sender;

        SessionCommandResult result = kickVoteService.TryCastVote(
            sender,
            voteYes,
            Time.realtimeSinceStartup,
            out ClientKickVoteData data,
            out KickVoteOutcome outcome,
            out ulong targetSteamID
        );

        if (SendCommandErrorIfFailed(sender, result)) return;

        OnKickVoteUpdated_Client(data);

        HandleKickVoteOutcome(outcome, targetSteamID);
    }
    
    /// <summary>
    /// Applies the final result of a kick vote after the vote service resolves it.
    /// Passing votes remove the target. Failed, expired, and cancelled votes only
    /// notify clients because no player should be removed.
    /// </summary>
    private void HandleKickVoteOutcome(KickVoteOutcome outcome, ulong targetSteamID)
    {
        switch (outcome)
        {
            case KickVoteOutcome.Passed:
                ExecuteVoteKick(targetSteamID);
                break;

            case KickVoteOutcome.Failed:
                OnKickVoteFinished_Client(false, "Kick vote failed.");
                break;

            case KickVoteOutcome.Expired:
                OnKickVoteFinished_Client(false, "Kick vote expired.");
                break;

            case KickVoteOutcome.Cancelled:
                OnKickVoteFinished_Client(false, "Kick vote cancelled.");
                break;
        }
    }

    private void ExecuteVoteKick(ulong targetSteamID)
    {
        SessionCommandResult result = playerCoordinator.TryRemovePlayerBySteamID(targetSteamID, out PlayerID targetPlayerID);

        if (!result.Success)
        {
            OnKickVoteFinished_Client(false, result.Message);
            return;
        }

        if (reconnectRoutines.ContainsKey(targetSteamID))
        {
            StopCoroutine(reconnectRoutines[targetSteamID]);
            reconnectRoutines.Remove(targetSteamID);
        }

        SendLocalPlayerKicked(targetPlayerID, "You were removed from this session by group vote.");
        BroadcastPlayerLeft(targetPlayerID, targetSteamID, "Removed by group vote.");
        OnKickVoteFinished_Client(true, "Player removed by group vote.");
        
        StartCoroutine(ForceDisconnectPlayerAfterKickNotice(targetPlayerID));
    }
    
    /// <summary>
    /// Gives the kicked client a brief moment to receive the kick message before
    /// the server closes its PurrNet connection.
    /// </summary>
    private IEnumerator ForceDisconnectPlayerAfterKickNotice(PlayerID targetPlayerID)
    {
        yield return new WaitForSecondsRealtime(0.25f);
        ForceDisconnectPlayer(targetPlayerID);
    }

    /// <summary>
    /// Server-authoritative transport kick. This closes the player's PurrNet connection
    /// so the feature does not rely on the kicked client voluntarily returning to menu.
    /// </summary>
    private void ForceDisconnectPlayer(PlayerID targetPlayerID)
    {
        NetworkManager netManager = NetworkManager.main;

        if (netManager == null || !netManager.isServer)
        {
            Debug.LogWarning("[SessionManager] Cannot kick player because the server NetworkManager is unavailable.");
            return;
        }

        if (!netManager.TryGetModule<PlayersManager>(out PlayersManager playersManager, true))
        {
            Debug.LogWarning("[SessionManager] Cannot kick player because PurrNet PlayersManager was not found.");
            return;
        }

        playersManager.KickPlayer(targetPlayerID);
    }
    
    /// <summary>
    /// Notifies the kick vote service that a participant is no longer available.
    /// Used when a player disconnects or voluntarily leaves while a vote is active.
    /// </summary>
    private void HandleKickVotePlayerLeft(ulong steamID)
    {
        if (!kickVoteService.HandlePlayerUnavailable( steamID, Time.realtimeSinceStartup, out ClientKickVoteData data, out KickVoteOutcome outcome,out ulong targetSteamID)) return;
        
        OnKickVoteUpdated_Client(data);
        HandleKickVoteOutcome(outcome, targetSteamID);
    }
    

    [ObserversRpc]
    private void OnKickVoteUpdated_Client(ClientKickVoteData data)
    {
        SessionEvents.InvokeKickVoteUpdated(data);
    }

    [ObserversRpc]
    private void OnKickVoteFinished_Client(bool succeeded, string message)
    {
        SessionEvents.InvokeKickVoteFinished(succeeded, message);
    }

    [TargetRpc]
    private void SendLocalPlayerKicked(PlayerID target, string message)
    {
        SessionEvents.InvokeLocalPlayerKicked(message);

        if (SessionModeManager.Instance != null)
        {
            SessionModeManager.Instance.ReturnToMenu();
        }
    }
    #endregion

    #region Error Handling
    /// <summary>
    /// Server-to-one-client RPC: sends a structured error to a specific client.
    /// Wraps the error code and message in a SessionErrorResponse, then fires it
    /// through SessionEvents so UI can display it without knowing about networking.
    /// TargetRpc ensures only the player who caused the error receives it.
    /// </summary>
    [TargetRpc]
    private void SendErrorToClient(PlayerID target, SessionErrorCode code, string message)
    {
        var error = new SessionErrorResponse(code, message);
        SessionEvents.InvokeSessionError(error);
        Debug.LogWarning($"[SessionManager] [Client] Error received: {code} - {message}");
    }

    private bool SendCommandErrorIfFailed(PlayerID target, SessionCommandResult result)
    {
        if (result.Success) return false;

        SendErrorToClient(target, result.ErrorCode, result.Message);
        return true;
    }

    #endregion
}
