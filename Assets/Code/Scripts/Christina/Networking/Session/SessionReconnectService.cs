using UnityEngine;
using PurrNet;
using PurrNet.Transports;
using System;
using UnityEngine.SceneManagement;
using System.Collections;

public class SessionReconnectService : MonoBehaviour, IReconnect
{
    public event Action OnConnectionLost;
    public event Action OnHostMigrating;
    public event Action OnReconnected;
    public event Action<string> OnReconnectFailed;

    private bool wasConnected;
    private bool isWaitingToReconnect;
    public bool IsAfk { get; private set; }

    [SerializeField] private float reconnectAttemptDelay = 2f;
    private NetworkManager subscribedNetworkManager;
    private Coroutine reconnectApprovalRoutine;
    private Coroutine reconnectRoutine;
    
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        ReconnectUIController reconnectUI = FindFirstObjectByType<ReconnectUIController>(FindObjectsInactive.Include);

        if (reconnectUI != null)
        {
            reconnectUI.InjectDependencies(this);
        }
        else
        {
            Debug.LogWarning("[SessionReconnectService] ReconnectUIController was not found.");
        }

        TrySubscribeToNetworkManager();

        SessionEvents.OnHostMigrationStarted += HandleHostMigrationStarted;
        SessionEvents.OnReconnectApproved += HandleReconnectApproved;
        SessionEvents.OnLocalSessionReady += HandleLocalSessionReady;
        SessionEvents.OnSessionError += HandleSessionError;
        
        if (SessionModeManager.Instance != null)
        {
            SessionModeManager.Instance.OnLocalTeardownStarted += ResetReconnectState;
        }
    }
    
    private void Update()
    {
        TrySubscribeToNetworkManager();
    }
    
    private void OnDestroy()
    {
        if (subscribedNetworkManager  != null)
        {
            subscribedNetworkManager.onClientConnectionState -= HandleClientConnectionState;
        }

        SessionEvents.OnHostMigrationStarted -= HandleHostMigrationStarted;
        SessionEvents.OnReconnectApproved -= HandleReconnectApproved;
        SessionEvents.OnLocalSessionReady -= HandleLocalSessionReady;
        SessionEvents.OnSessionError -= HandleSessionError;
        
        if (SessionModeManager.Instance != null)
        {
            SessionModeManager.Instance.OnLocalTeardownStarted -= ResetReconnectState;
        }
    }

    public void TriggerAfkReconnect()
    {
        if (isWaitingToReconnect) return;

        IsAfk = true;
        isWaitingToReconnect = true;

        Debug.Log("[SessionReconnectService] AFK reconnect triggered.");
        OnConnectionLost?.Invoke();
    }

    public void CancelAfkReconnect()
    {
        if (!IsAfk) return;

        Debug.Log("[SessionReconnectService] AFK cancelled — resuming gameplay.");

        IsAfk = false;
        isWaitingToReconnect = false;

        StopReconnectRoutine();
        OnReconnected?.Invoke();
    }


    private bool IsLocalTeardownInProgress()
    {
        return SessionModeManager.Instance != null &&
               SessionModeManager.Instance.IsLocallyInitiatedTeardown;
    }
    
    private void HandleClientConnectionState(ConnectionState state)
    {
        Debug.Log($"[SessionReconnectService] Client state changed: {state}");
        if (SceneManager.GetActiveScene().name == "MainMenu") return;

        if (state == ConnectionState.Connected)
        {
            wasConnected = true;
            if (isWaitingToReconnect && !IsAfk && reconnectApprovalRoutine == null)
            {
                Debug.Log("[SessionReconnectService] Transport connected: waiting for session reconnect approval.");
                reconnectApprovalRoutine = StartCoroutine(RequestReconnectApprovalRoutine());
            }
            return;
        }

        if (state != ConnectionState.Disconnecting && state != ConnectionState.Disconnected) return;
        
        if (IsLocalTeardownInProgress())
        {
            ResetReconnectState();
            return;
        }
        
        if (SessionModeManager.Instance == null) return;
        
        if (SessionModeManager.Instance.CurrentMode != SessionMode.CoOpClient && SessionModeManager.Instance.CurrentMode != SessionMode.DevClient) return;
        
        if (!wasConnected)
        {
            Debug.Log("[SessionReconnectService] Ignoring disconnect before first successful connection.");
            return;
        }
        
        if (isWaitingToReconnect) return;
        
        IsAfk = false;
        isWaitingToReconnect = true;
        OnConnectionLost?.Invoke();

        if (reconnectRoutine == null) reconnectRoutine = StartCoroutine(ReconnectRoutine());
        
    }
    
    private IEnumerator RequestReconnectApprovalRoutine()
    {
        float deadline = Time.realtimeSinceStartup + 5f;

        while (Time.realtimeSinceStartup < deadline)
        {
            if (SessionManager.Instance != null)
            {
                NetworkIdentity identity = SessionManager.Instance.GetComponent<NetworkIdentity>();

                if (identity != null && identity.isSpawned)
                {
                    SessionManager.Instance.RequestJoinSession("");
                    reconnectApprovalRoutine = null;
                    yield break;
                }
            }

            yield return null;
        }

        Debug.LogWarning("[SessionReconnectService] Could not request reconnect approval because SessionManager was not ready.");
        reconnectApprovalRoutine = null;
    }
    
    private void HandleReconnectApproved()
    {
        CompleteReconnect("session approval");
    }
    
    private void HandleLocalSessionReady()
    {
        wasConnected = true;
        Debug.Log("[SessionReconnectService] Local session ready: reconnect tracking armed.");

        if (isWaitingToReconnect &&
            NetworkManager.main != null &&
            NetworkManager.main.clientState == ConnectionState.Connected)
        {
            CompleteReconnect("local session ready");
        }
    }
    
    private void HandleSessionError(SessionErrorResponse error)
    {
        if (!isWaitingToReconnect) return;

        Debug.LogWarning($"[SessionReconnectService] Reconnect failed: {error.Code} - {error.Message}");

        IsAfk = false;
        isWaitingToReconnect = false;
        wasConnected = false;

        StopReconnectRoutine();

        OnReconnectFailed?.Invoke(error.Message);

        if (SessionModeManager.Instance != null)
        {
            SessionModeManager.Instance.ReturnToMenu();
        }
    }
    
    public float ReconnectTimeoutSeconds
    {
        get
        {
            if (SessionManager.Instance != null) return SessionManager.Instance.ReconnectTimeoutSeconds;

            return 30f;
        }
    }
    
    
    private void ResetReconnectState()
    {
        // Why: a teardown can start while "Reconnecting" is up, e.g. when the host leaves the
        // Steam lobby. Close the overlay, otherwise its countdown keeps running over the menu
        // and sends the player back to the menu again at zero.
        bool overlayWasOpen = isWaitingToReconnect;

        IsAfk = false;
        isWaitingToReconnect = false;
        wasConnected = false;
        StopReconnectRoutine();

        if (overlayWasOpen) OnReconnectFailed?.Invoke("The session ended.");
    }
    
    private void HandleHostMigrationStarted(string message)
    {
        if (SceneManager.GetActiveScene().name == "MainMenu") return;

        IsAfk = false;
        isWaitingToReconnect = false;
        StopReconnectRoutine();
        
        OnHostMigrating?.Invoke();
    }

    public void CancelAndReturnToMenu()
    {
        IsAfk = false;
        isWaitingToReconnect = false;
        wasConnected = false;
        
        StopReconnectRoutine();
        
        if (SessionModeManager.Instance != null) SessionModeManager.Instance.ReturnToMenu();
    }
    
    private void TrySubscribeToNetworkManager()
    {
        if (subscribedNetworkManager != null) return;
        if (NetworkManager.main == null) return;

        subscribedNetworkManager = NetworkManager.main;
        subscribedNetworkManager.onClientConnectionState += HandleClientConnectionState;
        wasConnected = subscribedNetworkManager.clientState == ConnectionState.Connected;
    }
    
    private IEnumerator ReconnectRoutine()
    {
        while (isWaitingToReconnect)
        {
            yield return new WaitForSecondsRealtime(reconnectAttemptDelay);

            if (IsAfk) continue;

            if (NetworkManager.main == null) continue;

            if (NetworkManager.main.clientState != ConnectionState.Disconnected) continue;

            Debug.Log("[SessionReconnectService] Trying to reconnect...");
            
            NetworkManager.main.StartClient();
        }

        reconnectRoutine = null;
    }
    
    private void CompleteReconnect(string source)
    {
        if (!isWaitingToReconnect) return;

        IsAfk = false;

        isWaitingToReconnect = false;
        wasConnected = true;
        StopReconnectRoutine();

        Debug.Log($"[SessionReconnectService] Reconnect completed by {source}.");
        OnReconnected?.Invoke();
    }

    private void StopReconnectRoutine()
    {
        if (reconnectRoutine != null)
        {
            StopCoroutine(reconnectRoutine);
            reconnectRoutine = null;
        }
        
        if (reconnectApprovalRoutine != null)
        {
            StopCoroutine(reconnectApprovalRoutine);
            reconnectApprovalRoutine = null;
        }
    }
}
