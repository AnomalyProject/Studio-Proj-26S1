using PurrNet;
using System;
using UnityEngine;
using UnityEngine.InputSystem;

public class AfkHandler : NetworkBehaviour, IAfk
{
    public event Action OnAfkDetected;
    public event Action OnAfkCancelled;

    public bool IsAfk { get; private set; }

    public float WarningSeconds => afkWarningSeconds;

    [Tooltip("Seconds of no input before the player is considered AFK.")]
    [SerializeField] private float afkThresholdSeconds = 120f; //tweek here

    [Tooltip("Seconds the AFK prompt counts down before the player is removed from the lobby.")]
    [SerializeField] private float afkWarningSeconds = 30f;

    private float idleTimer;
    private bool isTracking;

    private ReconnectUIController reconnectUI;
    private SessionReconnectService reconnectService;
    private bool isSetUp;

    // Why: Start ran on every avatar, so on a client each remote player's handler also tracked
    // local input and raised AFK. Only the local player's own avatar may track. Ownership can
    // arrive after the spawn (see PlayerOwnershipPresentation), so both hooks try.
    protected override void OnSpawned()
    {
        base.OnSpawned();
        TrySetUpForLocalOwner();
    }

    protected override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
    {
        base.OnOwnerChanged(oldOwner, newOwner, asServer);
        if (!asServer) TrySetUpForLocalOwner();
    }

    private void TrySetUpForLocalOwner()
    {
        if (isSetUp || !isOwner) return;

        if (isHost)
        {
            Debug.Log("[AfkHandler] AFK tracking is disabled for the host.");
            return;
        }

        isSetUp = true;

        reconnectUI = FindFirstObjectByType<ReconnectUIController>(FindObjectsInactive.Include);
        if (reconnectUI != null) reconnectUI.InjectAfkDependencies(this);
        else Debug.LogWarning("[AfkHandler] ReconnectUIController not found - AFK UI won't react.");

        reconnectService = FindFirstObjectByType<SessionReconnectService>(FindObjectsInactive.Include);
        if (reconnectService != null)
        {
            reconnectService.OnConnectionLost += HandleConnectionLost;
            reconnectService.OnReconnected += HandleReconnected;
            // Why: a named method, not a lambda, so OnDestroy removes the same delegate.
            reconnectService.OnReconnectFailed += HandleReconnectFailed;
        }
        else
        {
            Debug.LogWarning("[AfkHandler] SessionReconnectService not found - AFK will not pause during real disconnects.");
        }

        SubscribeToAllActions();
        StartTracking();
    }

    // Why: NetworkIdentity.OnDestroy raises the despawn events and the old private OnDestroy hid
    // it. Clean up only what TrySetUpForLocalOwner added, with the same references.
    protected override void OnDestroy()
    {
        base.OnDestroy();
        if (!isSetUp) return;

        UnsubscribeFromAllActions();

        if (reconnectUI != null) reconnectUI.ReleaseAfkDependencies(this);

        if (reconnectService != null)
        {
            reconnectService.OnConnectionLost -= HandleConnectionLost;
            reconnectService.OnReconnected -= HandleReconnected;
            reconnectService.OnReconnectFailed -= HandleReconnectFailed;
        }
    }

    private void Update()
    {
        if (!isTracking) return;

        // Why: the AFK kick is for the lobby only, so an idle player does not hold up the others
        // before a match. Nobody is removed during a match, and time spent there does not count.
        if (!IsInLobby())
        {
            ResetIdleTimer();
            return;
        }

        idleTimer += Time.unscaledDeltaTime;

        if (idleTimer >= afkThresholdSeconds)
        {
            TriggerAfk();
        }
    }
    private void SubscribeToAllActions()
    {
        if (InputBridge.Actions == null) return;

        foreach (InputActionMap map in InputBridge.Actions.asset.actionMaps)
        {
            foreach (InputAction action in map.actions)
            {
                action.performed += OnAnyActionPerformed;
            }
        }
    }

    private void UnsubscribeFromAllActions()
    {
        if (InputBridge.Actions == null) return;

        foreach (InputActionMap map in InputBridge.Actions.asset.actionMaps)
        {
            foreach (InputAction action in map.actions)
            {
                action.performed -= OnAnyActionPerformed;
            }
        }
    }

    private void OnAnyActionPerformed(InputAction.CallbackContext ctx)
    {
        if (IsAfk)
        {
            CancelAfk();
            return;
        }

        ResetIdleTimer();
    }
    private void StartTracking()
    {
        isTracking = true;
        ResetIdleTimer();
        Debug.Log("[AfkHandler] AFK tracking started.");
    }

    private void StopTracking()
    {
        isTracking = false;
        Debug.Log("[AfkHandler] AFK tracking paused (real disconnect in progress).");
    }

    private void ResetIdleTimer()
    {
        idleTimer = 0f;
    }

    private void TriggerAfk()
    {
        if (IsAfk) return;

        IsAfk = true;
        isTracking = false;
        ResetIdleTimer();

        Debug.Log("[AfkHandler] Player is AFK - showing the AFK prompt.");
        OnAfkDetected?.Invoke();
    }

    private void CancelAfk()
    {
        if (!IsAfk) return;

        IsAfk = false;
        ResetIdleTimer();
        StartTracking();

        Debug.Log("[AfkHandler] AFK cancelled by player input.");
        OnAfkCancelled?.Invoke();
    }

    // Why: the AFK prompt calls this when its countdown ends. In the lobby it asks the server to
    // remove this player, and the server checks the state again. Returns false when the player
    // stays (for example, the match started meanwhile), so the prompt only closes.
    public bool ConfirmAfkTimeout()
    {
        if (!IsAfk) return false;

        if (!IsInLobby() || SessionManager.Instance == null)
        {
            IsAfk = false;
            StartTracking();
            return false;
        }

        Debug.Log("[AfkHandler] AFK prompt ran out in the lobby - asking the server to remove this player.");
        SessionManager.Instance.RequestAfkRemoval();
        return true;
    }

    private static bool IsInLobby()
    {
        return GameStateManager.Instance != null && GameStateManager.Instance.CurrentState == GameState.Lobby;
    }

    private void HandleConnectionLost()
    {
        IsAfk = false;
        StopTracking();
    }

    private void HandleReconnected()
    {
        StartTracking();
    }

    private void HandleReconnectFailed(string reason) => HandleReconnected();
}

