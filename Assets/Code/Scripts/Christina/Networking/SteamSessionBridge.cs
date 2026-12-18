using UnityEngine;
using Steamworks;
using PurrNet.Steam;
using System.Collections;
using PurrNet;
using PurrNet.Transports;

public class SteamSessionBridge : MonoBehaviour
{
    public static SteamSessionBridge Instance { get; private set; }

    private CSteamID currentLobbyID;
    private bool isInLobby = false;
    private bool isCreatingLobby = false;
    private bool isSteamAvailable = false;

    //public getter for other classes to know which lobby we're in, if any. useful for things like the invite system.
    public CSteamID CurrentLobbyID => currentLobbyID;

    [SerializeField] private ELobbyType lobbyType = ELobbyType.k_ELobbyTypeFriendsOnly;
    
    // Host
    private HostStartupStatus currentHostStartupStatus;
    private int hostStartupAttemptID = 0;
    private Coroutine hostStartupCoroutine;
    private Coroutine joinCoroutine; 
    private const float clientConnectionTimeoutSeconds = 15f;

    private string pendingJoinPassword = "";
    public HostStartupStatus CurrentHostStartupStatus => currentHostStartupStatus;
    public event System.Action<HostStartupStatus> OnHostStartupStatusChanged;
    
    // Join
    private JoinStartupStatus currentJoinStartupStatus;
    private int joinStartupAttemptID = 0;
    private bool joinStartupInProgress = false;
    private CSteamID pendingJoinLobbyID;
    private enum JoinApprovalResult { Pending, Approved, Reconnected, Rejected }
    private JoinApprovalResult joinApprovalResult = JoinApprovalResult.Pending;

    public JoinStartupStatus CurrentJoinStartupStatus => currentJoinStartupStatus;
    public event System.Action<JoinStartupStatus> OnJoinStartupStatusChanged;
    
    private ulong pendingInviteLobbyId;
    private bool hasPendingInviteLobby;
    
    // tracks if LobbyCreated_t succeded for this boot attempt
    private bool hostLobbyCreated = false;

    // lets Steam callbacks know which host-start attempt they belong to
    private int activeHostStartupAttemptID = 0;
    
    private const float hostReadyTimeoutSeconds = 10f;
    private const float sessionReadyTimeoutSeconds = 5f;
    private const float steamPublishTimeoutSeconds = 10f;

    // steam callbacks (always listening)
    private Callback<LobbyEnter_t> lobbyEnteredCallback;
    private Callback<LobbyChatUpdate_t> lobbyChatUpdateCallback;
    private Callback<GameLobbyJoinRequested_t> joinRequestedCallback;
    private Callback<GameOverlayActivated_t> overlayActivatedCallback;
    
    private CSteamID pendingHostLobbyId;

    // Why: Steam picks a new lobby owner when the host leaves, so keep the host this client
    // connected to. OnLobbyChatUpdate compares against it.
    private CSteamID connectedHostSteamID;
    

    // steam callresults (one-shot for specific API calls)
    private CallResult<LobbyCreated_t> lobbyCreatedCallResult;

    public void SetPendingJoinPassword(string password) => pendingJoinPassword = password;

    private void Awake()
    {

        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    private void Start()
    {
        // safety check
        if (!SteamManager.Initialized) return;
        isSteamAvailable = true;  

        lobbyEnteredCallback = Callback<LobbyEnter_t>.Create(OnLobbyEntered);
        lobbyChatUpdateCallback = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
        joinRequestedCallback = Callback<GameLobbyJoinRequested_t>.Create(OnGameLobbyJoinRequested);
        overlayActivatedCallback = Callback<GameOverlayActivated_t>.Create(OnGameOverlayActivated);

        lobbyCreatedCallResult = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);

        SubscribeToSessionEvents();
        
        CheckForLaunchJoin();
    }
    
    private void CheckForLaunchJoin()
    {
        string[] args = System.Environment.GetCommandLineArgs();

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "+connect_lobby")
            {
                if (ulong.TryParse(args[i + 1], out ulong lobbyId))
                {
                    Debug.Log($"[SteamBridge] Launched with +connect_lobby {lobbyId}");

                    pendingInviteLobbyId = lobbyId;
                    hasPendingInviteLobby = true;

                    SetJoinStage(
                        JoinStartupStage.JoinRequestReceived,
                        $"Join requested via launch argument for lobby {lobbyId}");
                }
                else
                {
                    Debug.LogWarning($"[SteamBridge] Invalid lobby ID in launch args: {args[i + 1]}");
                }
                return;
            }
        }
    }
    
    public void CreateSteamLobby(int maxPlayers)
    {
        if (!SteamManager.Initialized)
        {
            Debug.LogWarning("[SteamBridge] Steam is not initialized, skipping lobby creation.");
            return;
        }

        isCreatingLobby = true;
        Debug.Log($"[SteamBridge] Creating steam lobby for {maxPlayers} players.");

        SteamAPICall_t apiCall = SteamMatchmaking.CreateLobby(
            lobbyType,
            maxPlayers
        );
        
        lobbyCreatedCallResult.Set(apiCall);
    }
    
    public bool TryGetPendingInviteLobby(out ulong lobbyId)
    {
        lobbyId = pendingInviteLobbyId;

        if (!hasPendingInviteLobby) return false;

        hasPendingInviteLobby = false;
        pendingInviteLobbyId = 0;
        return true;
    }
    
    public bool UpdateRichPresence(GameState state)
    {
        if (!SteamManager.Initialized) return false;
        
        string mapName = "";
        if (SessionManager.Instance != null && SessionManager.Instance.CurrentSession != null)
        {
            mapName = SessionManager.Instance.CurrentSession.MapName;
        }

        string status;
        
        switch (state)
        {
            case GameState.Menu:
                SteamFriends.SetRichPresence("steam_display", "#Status_InMenu");
                status = "In Menu";
                break;
            case GameState.Lobby:
                if (string.IsNullOrEmpty(mapName))
                {
                    SteamFriends.SetRichPresence("steam_display", "#Status_InLobby");
                }
                else
                {
                    SteamFriends.SetRichPresence("steam_display", "#Status_InLobbyWithMap");
                    SteamFriends.SetRichPresence("map", mapName);
                }
                status = string.IsNullOrEmpty(mapName) ? "In Lobby" : $"In Lobby — {mapName}";
                break;
            case GameState.Loading:
                SteamFriends.SetRichPresence("steam_display", "#Status_Loading");
                status = "Loading...";
                break;
            case GameState.InGame:
                if (string.IsNullOrEmpty(mapName))
                {
                    SteamFriends.SetRichPresence("steam_display", "#Status_InGame");
                }
                else
                {
                    SteamFriends.SetRichPresence("steam_display", "#Status_InGameWithMap");
                    SteamFriends.SetRichPresence("map", mapName);
                }
                status = string.IsNullOrEmpty(mapName) ? "In Game" : $"In Game — {mapName}";
                break;
            case GameState.PostGame:
                SteamFriends.SetRichPresence("steam_display", "#Status_PostGame");
                status = "Post Game..";
                break;
            default:
                status = "Unknown";
                break;
        }

        bool statusSet = SteamFriends.SetRichPresence("status", status);
        bool connectSet;

        // when connect has a key, Steam shows a "Join Game" button on your profile in the friends list. 
        // when someone clicks it Steam fires GameLobbyJoinRequested_t 
        if (state == GameState.Lobby && isInLobby)
        {
            connectSet = SteamFriends.SetRichPresence("connect", $"+connect_lobby {currentLobbyID}");
        }
        else
        {
            connectSet = SteamFriends.SetRichPresence("connect", "");
        }

        bool success = statusSet && connectSet;

        if (success)
        {
            Debug.Log($"[SteamBridge] Rich Presence updated: {status}");
        }
        else
        {
            Debug.LogWarning("[SteamBridge] Failed to fully update Rich Presence.");
        }

        return success;
    }
    
    public void RequestJoinLobbyById(ulong lobbyId)
    {
        CSteamID requestedLobby = new CSteamID(lobbyId);

        if (isInLobby && currentLobbyID == requestedLobby)
        {
            Debug.LogWarning("[SteamBridge] Already in this lobby, ignoring join request...");
            return;
        }

        joinStartupAttemptID++;
        joinStartupInProgress = true;
        joinApprovalResult = JoinApprovalResult.Pending;
        pendingJoinLobbyID = requestedLobby;

        SetJoinStage(
            JoinStartupStage.JoinRequestReceived,
            $"Join requested for lobby {requestedLobby}");

        if (isInLobby || isCreatingLobby)
        {
            LeaveSteamLobby();
            SetJoinStage(
                JoinStartupStage.LeavingPreviousLobby,
                "Leaving current Steam lobby before new join attempt.");
        }
        
        if (SessionModeManager.Instance == null)
        {
            Debug.LogError("[SteamBridge] SessionModeManager missing during join startup.");
            LeaveSteamLobby();
            return;
        }
        
        SessionModeManager.Instance.StartJoining();    
        
    }

    
    public void LeaveSteamLobby()
    {
        if (hostStartupCoroutine != null)
        {
            StopCoroutine(hostStartupCoroutine);
            hostStartupCoroutine = null;
        }

        if (joinCoroutine != null)
        {
            StopCoroutine(joinCoroutine);
            joinCoroutine = null;
        }

        joinStartupInProgress = false;
        isCreatingLobby = false;

        // Why: forget the old host, so a late lobby update cannot end a new session.
        connectedHostSteamID = new CSteamID();
        
        if (isInLobby)
        {
            // Steam API calls are guarded separately because during shutdown SteamManager may
            // have already called SteamAPI.Shutdown() before our OnDestroy runs.
            if (isSteamAvailable)
            {
                SteamMatchmaking.LeaveLobby(currentLobbyID);
                SteamFriends.ClearRichPresence();
            }
            
            currentLobbyID = new CSteamID();
            isInLobby = false;
            
            Debug.Log("[SteamBridge] Left Steam lobby and cleared Rich Presence");
        }
    }
    
    public bool IsLobbyMember(ulong steamID)
    {
        if (!isSteamAvailable || !isInLobby || !currentLobbyID.IsValid()) return false;
        
        int count = SteamMatchmaking.GetNumLobbyMembers(currentLobbyID);
        for (int i = 0; i < count; i++)
        {
            if (SteamMatchmaking.GetLobbyMemberByIndex(currentLobbyID, i).m_SteamID == steamID) return true;
        }
        return false;
    }
    

    private void OnDestroy()
    {
        UnsubscribeFromSessionEvents();
        LeaveSteamLobby();
        isSteamAvailable = false; 
    }

    private void OnApplicationQuit()
    {
        LeaveSteamLobby();
    }
    
    public void BeginSteamListenHost()
    {
        // prevnts two coroutines running simultaneously
        if (hostStartupCoroutine != null)
        {
            Debug.LogWarning("[SteamBridge:SteamHost]  Host startup is already running.");
            return;
        }
        
        // guards against stale network state from a previous session
        NetworkManager networkManager = NetworkManager.main;
        if (networkManager != null && (networkManager.isHost || networkManager.isServer || networkManager.isClient))
        {
            Debug.LogError("[SteamBridge:SteamHost] NetworkManager is still active from a previous session. Cannot start hosting.");
            SetBootStage(HostStartupStage.Failed,
                "NetworkManager is still active. Return to menu before hosting again.",
                HostStartupStage.HostStartRequest);
            return;
        }
        
        hostStartupAttemptID++;
        activeHostStartupAttemptID = hostStartupAttemptID;
        hostLobbyCreated = false;
        pendingHostLobbyId = new CSteamID();
        
        if (!SteamManager.Initialized)
        {
            SetBootStage(HostStartupStage.Failed,
                "SteamManager is not initialized. Cannot start Steam listen-host.", 
                HostStartupStage.HostStartRequest);
            return;
        }
        
        hostStartupCoroutine = StartCoroutine(BeginSteamListenHostRoutine());
    }
    
    // the role of this function is to turn this proccess into an observable one. a state machine.
    private void SetBootStage(HostStartupStage stage, string message, HostStartupStage? failureStage = null)
    {
        currentHostStartupStatus.Stage =  stage;
        currentHostStartupStatus.Message = message;
        currentHostStartupStatus.AttemptID = hostStartupAttemptID;
        currentHostStartupStatus.FailureStage = failureStage ?? HostStartupStage.Idle;
        
        NetworkManager networkManager = NetworkManager.main;
        currentHostStartupStatus.ActiveTransport = 
            networkManager != null && 
            networkManager.transport != null ? networkManager.transport.GetType().Name : "None";

        Debug.Log(
            $"[SteamBridge:SteamHost] Attempt={currentHostStartupStatus.AttemptID} " +
            $"Stage={currentHostStartupStatus.Stage} " +
            $"FailureStage={currentHostStartupStatus.FailureStage} " +
            $"Transport={currentHostStartupStatus.ActiveTransport} " +
            $"Message={currentHostStartupStatus.Message}");
        
        // event to be able to turn the diagnostics into usable data from other classes
        // instead of only logs in the console.
        OnHostStartupStatusChanged?.Invoke(currentHostStartupStatus);
    }
    
    public void BeginPendingSteamJoin()
    {
        if (!pendingJoinLobbyID.IsValid())
        {
            SetJoinStage(
                JoinStartupStage.Failed,
                "No pending Steam lobby ID was available after scene load.",
                ConnectionFailureSource.Steam);
            return;
        }
        
        if (!TryPrepareSteamClientTransport(NetworkManager.main))return;

        SteamMatchmaking.JoinLobby(pendingJoinLobbyID);

        SetJoinStage(
            JoinStartupStage.LobbyJoinRequested,
            $"Requested Steam lobby join for {pendingJoinLobbyID} after scene load.");
    }

    
    /// <summary>
    /// Using a coroutine because we need to wait accross frames for:
    /// StartHost() to fninsh connecting
    /// SessionManager to exist and create session data
    /// </summary>
    private IEnumerator BeginSteamListenHostRoutine()
    {
        SetBootStage(HostStartupStage.HostStartRequest, "[SteamSessionBridge] Host startup requested.");
        
        NetworkManager networkManager = NetworkManager.main;
        if (networkManager == null)
        {
            SetBootStage(HostStartupStage.Failed, "NetworkManager.main was not found.", HostStartupStage.NetworkManagerFound);
            hostStartupCoroutine = null;
            yield break;
        }
        
        SetBootStage(HostStartupStage.NetworkManagerFound, "Network Manager found!");

        var steamTransport = networkManager.GetComponent<SteamTransport>();
        var localTransport = networkManager.GetComponent<LocalTransport>();

        if (steamTransport == null)
        {
            SetBootStage(
                HostStartupStage.Failed,
                "SteamTransport component was missing on NetworkManager.",
                HostStartupStage.TransportValidated);
            hostStartupCoroutine = null;
            yield break;
        }

        steamTransport.enabled = true;
        if (localTransport != null) localTransport.enabled = false;

        networkManager.transport = steamTransport;

        // reseting the host client target to ourselves
        steamTransport.address = SteamUser.GetSteamID().m_SteamID.ToString();

        SetBootStage(
            HostStartupStage.TransportValidated,
            $"Active transport validated: {steamTransport.GetType().Name}, address={steamTransport.address}");

        
        networkManager.StartHost();
        SetBootStage(HostStartupStage.HostStarting, "StartHost() called. Waiting for listen-host readiness.");
        
        float hostDeadline = Time.realtimeSinceStartup + hostReadyTimeoutSeconds;
        while ((!networkManager.isHost && Time.realtimeSinceStartup < hostDeadline))
        {
            yield return null;
        }

        if (!networkManager.isHost)
        {
            SetBootStage(
                HostStartupStage.Failed,
                "Timed out waiting for NetworkManager.isHost to become true.",
                HostStartupStage.HostStarting);

            hostStartupCoroutine = null;
            yield break;
        }
        
        float sessionDeadline = Time.realtimeSinceStartup + sessionReadyTimeoutSeconds;
        
        // checking both here beacause transport readiness and gameplay session readiness are not the same thing.
        // We want network ready AND authoritative session ready
        while ((SessionManager.Instance == null || SessionManager.Instance.CurrentSession == null) &&
               Time.realtimeSinceStartup < sessionDeadline)
        {
            yield return null;
        }
        
        if (SessionManager.Instance == null || SessionManager.Instance.CurrentSession == null)
        {
            SetBootStage(
                HostStartupStage.Failed,
                "Timed out waiting for SessionManager.CurrentSession to be created.",
                HostStartupStage.HostReady);

            hostStartupCoroutine = null;
            yield break;
        }

        SetBootStage(HostStartupStage.HostReady, "Listen-host is ready and session data exists.");
        
        CreateSteamLobby(SessionManager.Instance.CurrentSession.MaxPlayers);
        SetBootStage(HostStartupStage.LobbyCreateRequested, "Steam lobby creation requested.");

        // adding timer because otherwise the coroutine can wait forever
        float steamDeadline = Time.realtimeSinceStartup + steamPublishTimeoutSeconds;
        // waiting for the Steam side to finish next steps
        while (currentHostStartupStatus.Stage != HostStartupStage.HostPublished &&
               currentHostStartupStatus.Stage != HostStartupStage.Failed &&
               Time.realtimeSinceStartup < steamDeadline)
        {
            yield return null;
        }

        if (currentHostStartupStatus.Stage != HostStartupStage.HostPublished &&
            currentHostStartupStatus.Stage != HostStartupStage.Failed)
        {
            SetBootStage(
                HostStartupStage.Failed,
                "Timed out waiting for Steam lobby creation/publish callbacks.",
                HostStartupStage.LobbyCreateRequested);

            RollbackFailedHostStartup();
        }

        hostStartupCoroutine = null;
    }
    
    private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
    {
        if (!isCreatingLobby)
        {
            Debug.LogWarning("[SteamBridge] Lobby created callback arrived, but no host lobby creation is in progress.");
            return;
        }
        
        isCreatingLobby = false; 
        
        // ioFailure means the request never reached Steam's servers
        if (ioFailure)
        {
            SetBootStage(
                HostStartupStage.Failed,
                "Steam lobby creation failed with IO failure.",
                HostStartupStage.LobbyCreateRequested);
            RollbackFailedHostStartup();
            return;
        }

        // m_eResult means that the request reached Steam servers but something went wrong. 
        if (result.m_eResult != EResult.k_EResultOK)
        {
            SetBootStage(
                HostStartupStage.Failed,
                $"Steam lobby creation failed: {result.m_eResult}",
                HostStartupStage.LobbyCreateRequested);
            RollbackFailedHostStartup();
            return;
        }
        
        currentLobbyID = new CSteamID(result.m_ulSteamIDLobby);
        pendingHostLobbyId = currentLobbyID;
        hostLobbyCreated = true;
        isInLobby = true;
        
        SetBootStage(
            HostStartupStage.LobbyCreated,
            $"Steam lobby created successfully. Lobby ID: {currentLobbyID}");

    }

    private void OnLobbyEntered(LobbyEnter_t callback)
    {
        // without this check, if the lobby was full or the player was banned, the code would still set
        // isInLobby = true and try to connect to the host. 
        if (callback.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    $"Failed to enter Steam lobby: {(EChatRoomEnterResponse)callback.m_EChatRoomEnterResponse}",
                    ConnectionFailureSource.Steam);

                joinStartupInProgress = false;
            }
            bool hostIsStartingUp = hostStartupCoroutine != null &&
                                    activeHostStartupAttemptID == currentHostStartupStatus.AttemptID;

            if (hostIsStartingUp)
            {
                SetBootStage(
                    HostStartupStage.Failed,
                    $"Failed to enter Steam lobby: {(EChatRoomEnterResponse)callback.m_EChatRoomEnterResponse}",
                    HostStartupStage.LobbyEnteredAsHost);
                RollbackFailedHostStartup();
            }
            return;
        }
        
        CSteamID enteredLobbyId = new CSteamID(callback.m_ulSteamIDLobby);
        currentLobbyID = enteredLobbyId;
        isInLobby = true;

        CSteamID lobbyOwner = SteamMatchmaking.GetLobbyOwner(currentLobbyID);
        bool isHost = lobbyOwner == SteamUser.GetSteamID();

        bool hostStartupInProgress = hostStartupCoroutine != null &&
                                     activeHostStartupAttemptID == currentHostStartupStatus.AttemptID;
        
        if (hostStartupInProgress && hostLobbyCreated && enteredLobbyId != pendingHostLobbyId)
        {
            Debug.LogWarning(
                $"[SteamBridge:SteamHost] Ignoring lobby enter for unexpected lobby {enteredLobbyId}. " +
                $"Expected {pendingHostLobbyId} for attempt {activeHostStartupAttemptID}.");
            return;
        }

        if (isHost)
        {

            SetBootStage(
                HostStartupStage.LobbyEnteredAsHost,
                $"Entered Steam lobby as host. Lobby ID: {currentLobbyID}");

            bool metadataPublished = SyncMetadataToSteamLobby();
            bool richPresencePublished = UpdateRichPresence(GameState.Lobby);

            if (!metadataPublished || !richPresencePublished)
            {
                SetBootStage(
                    HostStartupStage.Failed,
                    "Steam lobby was entered, but metadata or rich presence publishing failed.",
                    HostStartupStage.HostPublished);

                RollbackFailedHostStartup();
                return;
            }

            SetBootStage(
                HostStartupStage.HostPublished,
                "Steam host lobby published successfully.");
        }
        else
        {
            Debug.Log("[SteamBridge] Entered lobby as CLIENT: connecting to host...");
            
            if (joinStartupInProgress)
            {
                pendingJoinLobbyID = enteredLobbyId;

                SetJoinStage(
                    JoinStartupStage.LobbyEntered,
                    $"Entered Steam lobby {enteredLobbyId} as client.");
            }
            
            ConnectToHost(lobbyOwner);
        }
    }
    
    private void RollbackFailedHostStartup()
    {
        if (NetworkManager.main != null)
        {
            // only stop if actually running to avoid double-stop conflicts
            // with SessionModeManager.ReturnToMenu() which may have already stopped networking
            if (NetworkManager.main.isClient && !NetworkManager.main.isServer)
                NetworkManager.main.StopClient();
            else if (NetworkManager.main.isServer)
                NetworkManager.main.StopServer();
        }


        LeaveSteamLobby();

        hostLobbyCreated = false;
    }
    
    private void ConnectToHost(CSteamID hostSteamId)
    {
        Debug.Log($"[SteamBridge] Connecting PurrNet to host: {hostSteamId}");

        var networkManager = PurrNet.NetworkManager.main;
        if (networkManager == null)
        {
            Debug.LogError("[SteamBridge] NetworkManager not found!");
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    "NetworkManager not found while starting client connection.",
                    ConnectionFailureSource.Transport);

                joinStartupInProgress = false;
            }
            return;
        }
        
        if (!TryPrepareSteamClientTransport(networkManager)) return;

        var steamTransport = networkManager.transport as SteamTransport;
        if (steamTransport == null)
        {
            Debug.LogError("[SteamBridge] SteamTransport not assigned to NetworkManager!");
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    "SteamTransport was not assigned to the NetworkManager.",
                    ConnectionFailureSource.Transport);

                joinStartupInProgress = false;
            }
            
            return;
        }

        steamTransport.address = hostSteamId.m_SteamID.ToString();
        connectedHostSteamID = hostSteamId;
        
        if (joinStartupInProgress)
        {
            SetJoinStage(
                JoinStartupStage.TransportConnectStarting,
                $"Starting transport connection to host {hostSteamId}.");
        }
        
        networkManager.StartClient();
        
        if (joinCoroutine != null)
        {
            StopCoroutine(joinCoroutine);
            joinCoroutine = null;
        }
        // we use coroutine because StartClient() is asynchronous.
        // we need to wait for the response to send RPCs
        joinCoroutine = StartCoroutine(WaitForConnectionThenJoin());
    }
    
    // Helper function to reset the transport
    private bool TryPrepareSteamClientTransport(NetworkManager networkManager)
    {
        if (networkManager == null)
        {
            SetJoinStage(
                JoinStartupStage.Failed,
                "NetworkManager not found while preparing Steam client transport.",
                ConnectionFailureSource.Transport);

            joinStartupInProgress = false;
            return false;
        }

        SteamTransport steamTransport = networkManager.GetComponent<SteamTransport>();
        LocalTransport localTransport = networkManager.GetComponent<LocalTransport>();
        UDPTransport udpTransport = networkManager.GetComponent<UDPTransport>();

        if (steamTransport == null)
        {
            SetJoinStage(
                JoinStartupStage.Failed,
                "SteamTransport component was missing on NetworkManager.",
                ConnectionFailureSource.Transport);

            joinStartupInProgress = false;
            return false;
        }

        steamTransport.enabled = true;
        if (localTransport != null) localTransport.enabled = false;
        if (udpTransport != null) udpTransport.enabled = false;

        networkManager.transport = steamTransport;
        return true;
    }
    
    private IEnumerator WaitForConnectionThenJoin()
    {
        float deadline = Time.realtimeSinceStartup + clientConnectionTimeoutSeconds;
        var networkManager = NetworkManager.main;

        // wait until PurrNet reports that the client is connected
        while (networkManager != null && !networkManager.isClient && Time.realtimeSinceStartup < deadline) yield return null;
        if (networkManager == null || !networkManager.isClient)
        {
            Debug.LogError("[SteamBridge] Failed to connect to host via PurrNet");
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    "Failed to connect to host through PurrNet transport.",
                    ConnectionFailureSource.Transport);

                joinStartupInProgress = false;
            }

            joinCoroutine = null;
            yield break;
        }

        while (SessionManager.Instance == null && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        if (SessionManager.Instance == null)
        {

            Debug.LogError("[SteamBridge] SessionManager not available after connecting");
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    "SessionManager was not available after client connection.",
                    ConnectionFailureSource.Transport);

                joinStartupInProgress = false;
            }
            joinCoroutine = null;
            yield break;
        }
        var identity = SessionManager.Instance.GetComponent<NetworkIdentity>();
        while (identity != null && !identity.isSpawned && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        if (identity == null || !identity.isSpawned)
        {
            Debug.LogError("[SteamBridge] SessionManager exists but is not network-spawned");
            if (joinStartupInProgress)
            {
                SetJoinStage(
                    JoinStartupStage.Failed,
                    "SessionManager was not network-spawned in time.",
                    ConnectionFailureSource.Transport);

                joinStartupInProgress = false;
            }
            joinCoroutine = null;
            yield break;
        }

        if (joinStartupInProgress)
        {
            SetJoinStage(
                JoinStartupStage.TransportConnected,
                "Transport connected to host successfully.");
        }
        
        if (joinStartupInProgress)
        {
            SetJoinStage(
                JoinStartupStage.SessionJoinRequested,
                "Transport connected. Requesting session approval from host.");
        }
        
        if (!joinStartupInProgress || joinApprovalResult == JoinApprovalResult.Approved || joinApprovalResult == JoinApprovalResult.Reconnected)
        {
            joinCoroutine = null;
            yield break;
        }
        
        joinApprovalResult = JoinApprovalResult.Pending;

        SessionManager.Instance.RequestJoinSession(pendingJoinPassword);
        pendingJoinPassword = "";

        // waiting for the host to approve or reject, with a timeout
        float approvalDeadline = Time.realtimeSinceStartup + clientConnectionTimeoutSeconds;

        while (joinApprovalResult == JoinApprovalResult.Pending && joinStartupInProgress && Time.realtimeSinceStartup < approvalDeadline)
        {
            yield return null;
        }

        // success or local teardown happened, so stop cleanly
        if (!joinStartupInProgress || joinApprovalResult == JoinApprovalResult.Approved || joinApprovalResult == JoinApprovalResult.Reconnected)
        {
            joinCoroutine = null;
            yield break;
        }

        Debug.LogError("[SteamBridge] Timed out waiting for session join approval from host.");
        if (joinStartupInProgress)
        {
            SetJoinStage(
                JoinStartupStage.Failed,
                "Timed out waiting for host to approve session join.",
                ConnectionFailureSource.SessionApproval);

            joinStartupInProgress = false;
        }

        joinCoroutine = null;
    }

    private void OnLobbyChatUpdate(LobbyChatUpdate_t callback)
    {
        CSteamID changedUser = new CSteamID(callback.m_ulSteamIDUserChanged);
        string userName = SteamFriends.GetFriendPersonaName(changedUser);

        var changeType = (EChatMemberStateChange)callback.m_rgfChatMemberStateChange;

        if (changeType.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeEntered))
        {
            Debug.Log($"[SteamBridge] {userName} joined the Steam lobby");
        }

        if (changeType.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeLeft) ||
            changeType.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeDisconnected))
        {
            Debug.Log($"[SteamBridge] {userName} left the Steam lobby ({changeType})");

            // Why: the host closed the game or crashed, so its session-ending notice never came.
            // Only Left: on Disconnected the host lost its connection to Steam, the session may
            // still recover, and the reconnect timeout stays.
            bool hostLeft = changeType.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeLeft) &&
                            new CSteamID(callback.m_ulSteamIDLobby) == currentLobbyID &&
                            connectedHostSteamID.IsValid() && changedUser == connectedHostSteamID;

            if (hostLeft && SessionModeManager.Instance != null) SessionModeManager.Instance.HandleHostLeft();
        }
    }

    // Why: Shift+Tab (or the Steam button) over gameplay left the player in gameplay input with a
    // locked cursor. Co-op cannot pause time, so opening the overlay opens the pause menu, as Escape does.
    private void OnGameOverlayActivated(GameOverlayActivated_t data)
    {
        // Why: on close the pause menu stays open on purpose; the player resumes when ready.
        if (data.m_bActive == 0) return;

        Debug.Log($"[SteamBridge] Steam overlay opened (by player: {data.m_bUserInitiated}, input: {InputBridge.CurrentContext})");

        // Why: the lobby's Invite button opens the overlay itself; that must not open the pause menu.
        if (!data.m_bUserInitiated) return;

        // Why: same rule as the Escape key (GlobalInputCallbacks.OnToggleUI).
        if (InputBridge.CurrentContext == InputBridge.InputContext.Player ||
            InputBridge.CurrentContext == InputBridge.InputContext.noClip)
        {
            InputBridge.SetContext(InputBridge.InputContext.UI);
        }
    }

    private void OnGameLobbyJoinRequested(GameLobbyJoinRequested_t callback)
    {
        ulong lobbyId = callback.m_steamIDLobby.m_SteamID;

        Debug.Log($"[SteamBridge] Steam invite requested for lobby: {callback.m_steamIDLobby}");

        if (PasswordProtectedLobby.Instance != null)
        {
            PasswordProtectedLobby.Instance.TryJoinLobby(lobbyId);
            return;
        }

        pendingInviteLobbyId = lobbyId;
        hasPendingInviteLobby = true;
    }
    
    // note: only lobby owner can set the metadata
    private bool SyncMetadataToSteamLobby()
    {
        if (!isSteamAvailable) return false; 
        if (!isInLobby) return false;
        
        // only the lobby owner can set metadata
        if (SteamMatchmaking.GetLobbyOwner(currentLobbyID) != SteamUser.GetSteamID()) return false;
        
        if (SessionManager.Instance == null) return false;
        var session = SessionManager.Instance.CurrentSession;
        if (session == null) return false;

        bool success = true;

        // everything inside the metadata are strings + keys have 255 character limit. Should keep them short.
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "session_id", session.SessionId);
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "map_name", session.MapName);
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "game_mode", session.GameMode);
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "host_name", SteamFriends.GetPersonaName());
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "player_count", session.Players.Count.ToString());
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "max_players", session.MaxPlayers.ToString());
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "game_state", GameStateManager.Instance.CurrentState.ToString());
        success &= SteamMatchmaking.SetLobbyData(currentLobbyID, "game_version", Application.version);
        
        
        // sync custom properties with prefix to avoid key collisions, for example
        // if someone calls session.SetCustomProperty("map_name", "something"), without a prefix it would
        // overwrite the reserved map_name key. Namespacing prevents that kind of collisions.
        foreach (var kvp in session.CustomProperties)
        {
            success &= SteamMatchmaking.SetLobbyData(currentLobbyID, $"custom_{kvp.Key}", kvp.Value);
        }

        if (success)
        {
            Debug.Log("[SteamBridge] Lobby metadata successfully synced to Steam");
        }
        else
        {
            Debug.LogWarning("[SteamBridge] One or more Steam lobby metadata writes failed.");
        }

        return success;
    }
    
    private void SetJoinStage(JoinStartupStage stage,string message, ConnectionFailureSource failureSource = ConnectionFailureSource.None)
    {
        currentJoinStartupStatus.Stage = stage;
        currentJoinStartupStatus.Message = message;
        currentJoinStartupStatus.AttemptID = joinStartupAttemptID;
        currentJoinStartupStatus.FailureSource = failureSource;
        currentJoinStartupStatus.TargetLobbyId = pendingJoinLobbyID.IsValid() ? pendingJoinLobbyID.ToString() : "None";

        Debug.Log(
            $"[SteamBridge:Join] Attempt={currentJoinStartupStatus.AttemptID} " +
            $"Stage={currentJoinStartupStatus.Stage} " +
            $"FailureSource={currentJoinStartupStatus.FailureSource} " +
            $"TargetLobby={currentJoinStartupStatus.TargetLobbyId} " +
            $"Message={currentJoinStartupStatus.Message}");

        OnJoinStartupStatusChanged?.Invoke(currentJoinStartupStatus);
    }
    
    private void SyncMetadataToSteamLobbyFromEvent()
    {
        SyncMetadataToSteamLobby();
    }
    
    private void SubscribeToSessionEvents()
    {
        SessionEvents.OnPlayerJoined += OnPlayerJoinedSession;
        SessionEvents.OnPlayerLeft += OnPlayerLeftSession;
        SessionEvents.OnSessionDataChanged += SyncMetadataToSteamLobbyFromEvent;
        if (GameStateManager.Instance != null)
        {
            GameStateManager.Instance.OnStateChanged += OnGameStateChanged;    
        }
        SessionEvents.OnSessionError += OnSessionErrorReceived;
        SessionEvents.OnPlayerJoined += OnLocalPlayerJoinApproved;
        SessionEvents.OnReconnectApproved += OnLocalPlayerReconnectApproved;

    }
    
    private void UnsubscribeFromSessionEvents()
    {
        SessionEvents.OnPlayerJoined -= OnPlayerJoinedSession;
        SessionEvents.OnPlayerLeft -= OnPlayerLeftSession;
        SessionEvents.OnSessionDataChanged -= SyncMetadataToSteamLobbyFromEvent;
        if (GameStateManager.Instance != null)
        {
            GameStateManager.Instance.OnStateChanged -= OnGameStateChanged;   
        }
        SessionEvents.OnSessionError -= OnSessionErrorReceived;
        SessionEvents.OnPlayerJoined -= OnLocalPlayerJoinApproved;
        SessionEvents.OnReconnectApproved -= OnLocalPlayerReconnectApproved;

    }

    private void OnLocalPlayerJoinApproved(ulong steamID, string displayName)
    {
        SyncMetadataToSteamLobby();

        if (!joinStartupInProgress) return;
        if (steamID != SteamUser.GetSteamID().m_SteamID) return;

        joinApprovalResult = JoinApprovalResult.Approved;
        SetJoinStage(JoinStartupStage.SessionJoinApproved, $"Session join approved for local player {displayName}.");

        joinStartupInProgress = false;
    }

    private void OnPlayerJoinedSession(ulong steamID, string displayName)
    {
        SyncMetadataToSteamLobby();
    }

    private void OnPlayerLeftSession(ulong steamID, string reason)
    {
        SyncMetadataToSteamLobby();
    }
    
    private void OnSessionErrorReceived(SessionErrorResponse error)
    {
        if (!joinStartupInProgress) return;
        
        joinApprovalResult = JoinApprovalResult.Rejected;
        
        SetJoinStage(
            JoinStartupStage.Failed,
            $"Session join failed: {error.Code} - {error.Message}",
            ConnectionFailureSource.SessionApproval);

        joinStartupInProgress = false;
    }
    
    private void OnLocalPlayerReconnectApproved()
    {
        if (!joinStartupInProgress) return;

        joinApprovalResult = JoinApprovalResult.Reconnected;

        SetJoinStage(
            JoinStartupStage.SessionJoinApproved,
            "Session reconnect approved for local player.");

        joinStartupInProgress = false;
    }


    // todo: call SteamMatchmaking.SetLobbyJoinable(currentLobbyId, false)
    //      when transitioning to Loading/InGame so steam-level joins are blocked
    //      entirely.
    private void OnGameStateChanged(GameState previous, GameState next)
    {
        UpdateRichPresence(next);
        SyncMetadataToSteamLobby();

        if (next == GameState.Menu)
        {
            LeaveSteamLobby();
        }
        
    }

    public bool TryOpenInviteOverlay()
    {
        if (!isSteamAvailable)
        {
            Debug.LogWarning("[SteamBridge] Cannot open invite overlay: Steam is not available.");
            return false;
        }

        if (!isInLobby || !currentLobbyID.IsValid())
        {
            Debug.LogWarning("[SteamBridge] Cannot open invite overlay: not in a Steam lobby.");
            return false;
        }

        SteamFriends.ActivateGameOverlayInviteDialog(currentLobbyID);
        return true;
    }

    public bool TrySetLobbyVisibility(string visibility)
    {
        if (!isSteamAvailable || !isInLobby) return false;

        if (SteamMatchmaking.GetLobbyOwner(currentLobbyID) != SteamUser.GetSteamID()) return false;

        ELobbyType newLobbyType = visibility == "Public" ? ELobbyType.k_ELobbyTypePublic : ELobbyType.k_ELobbyTypeFriendsOnly;
        
        bool success = SteamMatchmaking.SetLobbyType(currentLobbyID, newLobbyType);

        if (success) lobbyType = newLobbyType;

        return success;
    }

    public bool TrySetLobbyMaxPlayers(int maxPlayers)
    {
        if (!isSteamAvailable || !isInLobby) return false;

        if (SteamMatchmaking.GetLobbyOwner(currentLobbyID) != SteamUser.GetSteamID()) return false;

        if (maxPlayers < 2 || maxPlayers > 4) return false;

        return SteamMatchmaking.SetLobbyMemberLimit(currentLobbyID, maxPlayers);
    }
}
