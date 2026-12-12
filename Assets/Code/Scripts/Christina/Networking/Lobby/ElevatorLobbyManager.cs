using System.Collections;
using UnityEngine;
using PurrNet;

public class ElevatorLobbyManager : NetworkBehaviour
{
    [SerializeField] private ElevatorExit elevatorExit;
    [SerializeField] private float loadDelay = 2f;
    
    private Coroutine loadCoroutine;
    
    // Why: the server must notice a disconnect while the doors close or during loadDelay.
    // OnSpawned() runs once per peer (also on the host), so the handler is added once.
    protected override void OnSpawned()
    {
        base.OnSpawned();
        if (isServer) SessionManager.OnServerSessionChanged += HandleServerSessionChanged;
    }

    protected override void OnDespawned()
    {
        base.OnDespawned();
        SessionManager.OnServerSessionChanged -= HandleServerSessionChanged;
    }

    // Why: PurrNet skips OnDespawned while the app quits (also when Play mode stops), and the
    // static event outlives this object. Removing a handler twice is safe.
    protected override void OnDestroy()
    {
        base.OnDestroy();
        SessionManager.OnServerSessionChanged -= HandleServerSessionChanged;
    }

    // Why: a disconnect resets every ready flag (TryMarkDisconnected -> ResetReadyStates), so the
    // start would fail later. Abort as soon as the departure is no longer valid, but only while
    // still in Lobby: once the match load has started there is nothing to undo.
    private void HandleServerSessionChanged()
    {
        SessionManager session = SessionManager.Instance;
        if (session == null || session.CurrentSession == null) return;
        if (session.CurrentElevatorState == ElevatorLobbyState.Open) return;
        if (GameStateManager.Instance == null || GameStateManager.Instance.CurrentState != GameState.Lobby) return;

        if (!session.CurrentSession.AllPlayersReadyInElevator)
            AbortDeparture("A player disconnected or left the elevator.");
    }
    
    public void PlayerEntered(PlayerID playerID)
    {
        SessionManager.Instance.SetPlayerInElevator(playerID, true);
    }

    public void PlayerExited(PlayerID playerID)
    {
        SessionManager.Instance.SetPlayerInElevator(playerID, false);

        if (SessionManager.Instance.CurrentElevatorState == ElevatorLobbyState.DoorsClosing) CancelDeparture();
    }
    
    private void StartDeparture()
    {
        if (SessionManager.Instance.CurrentElevatorState != ElevatorLobbyState.Open) return;

        SessionManager.Instance.SetElevatorState(ElevatorLobbyState.DoorsClosing);
        PlayCloseDoors();
    }
    
    // Why: PlayerExited still calls this. It now goes through AbortDeparture, which also turns
    // the button back on; RequestDeparture had turned it off, so after a cancel it stayed dead.
    private void CancelDeparture() => AbortDeparture("A player left the elevator.");

    // Why: one way back to a usable lobby after any failure once the doors started closing:
    // Open state, button on, doors open, and no black fade on any screen.
    private void AbortDeparture(string reason)
    {
        if (loadCoroutine != null)
        {
            StopCoroutine(loadCoroutine);
            loadCoroutine = null;
        }

        Debug.LogWarning($"[ElevatorLobbyManager] Departure aborted: {reason}");

        SessionManager.Instance.SetElevatorState(ElevatorLobbyState.Open);
        if (elevatorExit != null) elevatorExit.SetInteraction(active: true);
        PlayOpenDoors();
        PlayFadeOut();
    }

    public void OnDoorsFullyClosed()
    {
        // Why: this runs on every peer from an animation event, also when the server refused the
        // departure, and each peer faded to black with nothing to fade it back. Now only the
        // server fades, and only for a departure it accepted. AbortDeparture fades back out.
        if (!isServer) return;
        if (SessionManager.Instance.CurrentElevatorState != ElevatorLobbyState.DoorsClosing) return;

        SessionManager.Instance.SetElevatorState(ElevatorLobbyState.DoorsClosed);

        // Why: the state change runs HandleServerSessionChanged, which may have aborted already.
        if (SessionManager.Instance.CurrentElevatorState != ElevatorLobbyState.DoorsClosed) return;

        // Why: fade here, when the doors close, as before. The screen is black during loadDelay,
        // and a failed start or a disconnect fades it back through AbortDeparture.
        PlayFadeIn();
        loadCoroutine = StartCoroutine(LoadAfterDelay());
    }

    private IEnumerator LoadAfterDelay()
    {
        yield return new WaitForSeconds(loadDelay);
        loadCoroutine = null;

        // Why: the result was ignored, so a failed start left everyone in DoorsClosed behind a
        // black screen. On success BlackFadeManager fades out by itself when the next level loads.
        if (!SessionManager.Instance.TryStartMatchFromServer())
            AbortDeparture("The match could not start.");
    }

    private void PlayCloseDoors()
    {
        if (elevatorExit == null) return;

        elevatorExit.CloseDoors();
        CloseDoors_ObserversRpc();
    }

    private void PlayOpenDoors()
    {
        if (elevatorExit == null) return;

        elevatorExit.OpenDoors();
        OpenDoors_ObserversRpc();
    }
    
    public void RequestDeparture()
    {
        if (!isServer) return;
        if (SessionManager.Instance == null) return;

        if (!SessionManager.Instance.CanStartElevatorSequence())
            return;

        elevatorExit.SetInteraction(active: false);
        StartDeparture();
    }

    [ObserversRpc(runLocally: false)]
    private void CloseDoors_ObserversRpc()
    {
        if (elevatorExit != null) elevatorExit.CloseDoors();
    }

    [ObserversRpc(runLocally: false)]
    private void OpenDoors_ObserversRpc()
    {
        if (elevatorExit != null) elevatorExit.OpenDoors();
    }

    // Why: same pattern as PlayCloseDoors: the host runs it directly and the RPC reaches the
    // clients. FadeIn/FadeOut return early when already at that target, so a repeat is harmless.
    private void PlayFadeIn()
    {
        BlackFadeManager.Instance?.FadeIn();
        FadeIn_ObserversRpc();
    }

    private void PlayFadeOut()
    {
        BlackFadeManager.Instance?.FadeOut();
        FadeOut_ObserversRpc();
    }

    [ObserversRpc(runLocally: false)]
    private void FadeIn_ObserversRpc() => BlackFadeManager.Instance?.FadeIn();

    [ObserversRpc(runLocally: false)]
    private void FadeOut_ObserversRpc() => BlackFadeManager.Instance?.FadeOut();
}
