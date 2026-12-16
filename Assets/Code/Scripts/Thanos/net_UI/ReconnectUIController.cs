using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using UnityEngine.SceneManagement;

public class ReconnectUIController : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private GameObject overlayPanel;
    [SerializeField] private TMP_Text headerText;
    [SerializeField] private TMP_Text statusText;
    [SerializeField] private TMP_Text timerText;

    [SerializeField] private Slider fillSlider;
    [SerializeField] private Slider backgroundSlider;

    [Header("Toast Reference")]
    [SerializeField] private GameObject toastPanel;
    [SerializeField] private TMP_Text toastText;

    [Header("Settings")]
    [SerializeField] private float sliderSpeed = 1f;

    private IReconnect _networkService;
    private IAfk _afkService;
    private Coroutine _countdownRoutine;
    private Coroutine _toastRoutine;
    private bool _afkPromptVisible;

    private void Update()
    {
#if UNITY_EDITOR
        if (Input.GetKeyDown(KeyCode.Alpha9)) HandleConnectionLost();
        if (Input.GetKeyDown(KeyCode.Alpha0)) HandleReconnected();
        if (Input.GetKeyDown(KeyCode.Alpha8)) HandleAfkDetected();   // debug: simulate AFK
#endif
    }

    public void InjectDependencies(IReconnect networkService)
    {
        _networkService = networkService;

        _networkService.OnConnectionLost += HandleConnectionLost;
        _networkService.OnHostMigrating += HandleHostMigrating;
        _networkService.OnReconnected += HandleReconnected;
        _networkService.OnReconnectFailed += HandleReconnectFailed;

        ResetUIState();
    }
    // Why: the local avatar is replaced on every scene change. Drop the old handler and close a
    // prompt it left open, otherwise it stays on screen with nobody left to close it.
    public void InjectAfkDependencies(IAfk afkService)
    {
        ReleaseAfkDependencies(_afkService);

        _afkService = afkService;
        _afkService.OnAfkDetected += HandleAfkDetected;
        _afkService.OnAfkCancelled += HandleAfkCancelled;
    }

    // Why: AfkHandler.OnDestroy calls this, e.g. when the player returns to the menu.
    public void ReleaseAfkDependencies(IAfk afkService)
    {
        if (afkService == null || afkService != _afkService) return;

        _afkService.OnAfkDetected -= HandleAfkDetected;
        _afkService.OnAfkCancelled -= HandleAfkCancelled;
        _afkService = null;

        if (_afkPromptVisible) CloseAfkPrompt();
    }
    private void HandleConnectionLost()
    {
        ShowOverlay("Connection Lost", "Reconnecting");
    }

    private void HandleHostMigrating()
    {
        ShowOverlay("Connection Lost", "Host disconnected — migrating session...");
    }
    private void HandleReconnected()
    {
        if (_countdownRoutine != null) StopCoroutine(_countdownRoutine);

        _afkPromptVisible = false;
        overlayPanel.SetActive(false);
        RestoreGameplayInput();

        if (_toastRoutine != null) StopCoroutine(_toastRoutine);
        _toastRoutine = StartCoroutine(ShowToastRoutine("Reconnected!"));
    }

    private void HandleReconnectFailed(string reason)
    {
        ResetUIState();
        RestoreGameplayInput();
    }
    // Why: AFK is not a network problem, so "Connection Lost" was false. The team keeps the AFK
    // kick for the lobby only: the prompt asks first, any input closes it (HandleAfkCancelled),
    // and only when its countdown ends does the player leave the lobby (HandleAfkTimeout).
    private void HandleAfkDetected()
    {
        // Why: no handler only happens with the Editor debug key on the host; 30 s is the default.
        float warningSeconds = _afkService != null ? _afkService.WarningSeconds : 30f;

        _afkPromptVisible = ShowOverlay("Are you still there?", "Press any key to stay.",
            warningSeconds, "Leaving the lobby in ", HandleAfkTimeout);
        RestoreGameplayInput();
    }

    private void HandleAfkCancelled()
    {
        // Why: only close the AFK prompt, never a real "Connection Lost" overlay.
        if (!_afkPromptVisible) return;
        CloseAfkPrompt();

        if (_toastRoutine != null) StopCoroutine(_toastRoutine);
        _toastRoutine = StartCoroutine(ShowToastRoutine("Welcome back!"));
    }

    // Why: the server removes the player only in the lobby. If the player stays (for example,
    // the match started meanwhile), the prompt just closes.
    private void HandleAfkTimeout()
    {
        if (_afkService != null && _afkService.ConfirmAfkTimeout())
        {
            timerText.text = "Leaving the lobby...";
            return;
        }

        CloseAfkPrompt();
    }

    private void CloseAfkPrompt()
    {
        _afkPromptVisible = false;

        if (_countdownRoutine != null) StopCoroutine(_countdownRoutine);
        _countdownRoutine = null;

        overlayPanel.SetActive(false);
        timerText.text = "";
    }

    private void ShowOverlay(string header, string status)
    {
        float timeoutSeconds = _networkService != null ? _networkService.ReconnectTimeoutSeconds : 30f;
        ShowOverlay(header, status, timeoutSeconds, "Reconnect timeout: ", HandleTimeout);
    }

    // Why: the reconnect overlays and the AFK prompt share the panel but not the countdown. Each
    // passes its own length, timer text and what happens at zero. Returns false in the main menu.
    private bool ShowOverlay(string header, string status, float countdownSeconds, string timerPrefix, Action onTimeout)
    {
        if (SceneManager.GetActiveScene().name == "MainMenu") return false;

        _afkPromptVisible = false;

        if (_toastRoutine != null) StopCoroutine(_toastRoutine);
        toastPanel.SetActive(false);
        toastText.text = "";

        overlayPanel.SetActive(true);
        headerText.text = header;
        statusText.text = status;

        LockReconnectInput();

        if (_countdownRoutine != null) StopCoroutine(_countdownRoutine);
        _countdownRoutine = StartCoroutine(CountdownRoutine(countdownSeconds, timerPrefix, onTimeout));
        return true;
    }

    private IEnumerator CountdownRoutine(float countdownSeconds, string timerPrefix, Action onTimeout)
    {
        float timeLeft = Mathf.Max(1f, countdownSeconds);

        float marqueeAge = 0f;
        float initialFill = 0.3f;

        fillSlider.value = initialFill;

        while (timeLeft > 0)
        {
            int secondsLeft = Mathf.CeilToInt(timeLeft);
            timerText.text = $"{timerPrefix}{secondsLeft / 60}:{secondsLeft % 60:D2}";

            if (fillSlider != null && backgroundSlider != null)
            {
                marqueeAge += Time.unscaledDeltaTime * sliderSpeed;

                float cycleProgress = marqueeAge % 2f;

                if (cycleProgress < 1f)
                {
                    fillSlider.value = cycleProgress + initialFill;
                    backgroundSlider.value = cycleProgress;
                }
                else
                {
                    fillSlider.value = (cycleProgress - 1f) + initialFill;
                    backgroundSlider.value = cycleProgress - 1f;
                }
            }

            timeLeft -= Time.unscaledDeltaTime;
            yield return null;
        }

        _countdownRoutine = null;
        onTimeout?.Invoke();
    }

    private IEnumerator ShowToastRoutine(string message)
    {
        toastPanel.SetActive(true);
        toastText.text = message;

        yield return new WaitForSecondsRealtime(2.5f);

        toastPanel.SetActive(false);
    }

    private void HandleTimeout()
    {
        Debug.Log("[ReconnectUI] Timeout reached. Returning to menu.");

        ResetUIState();
        RestoreGameplayInput();
        _networkService?.CancelAndReturnToMenu();
    }

    public void OnReturnToMenuClicked()
    {
        HandleTimeout();
    }
    private void ResetUIState()
    {
        // Why: whatever was on screen is gone, including an AFK prompt.
        _afkPromptVisible = false;

        if (_countdownRoutine != null) StopCoroutine(_countdownRoutine);
        if (_toastRoutine != null) StopCoroutine(_toastRoutine);

        overlayPanel.SetActive(false);
        toastPanel.SetActive(false);

        timerText.text = "";
        toastText.text = "";
    }

    private void LockReconnectInput()
    {
        InputBridge.SetContext(InputBridge.InputContext.None);
    }

    private void RestoreGameplayInput()
    {
        InputBridge.SetContext(InputBridge.InputContext.Player);
    }
    private void OnDestroy()
    {
        if (_networkService != null)
        {
            _networkService.OnConnectionLost -= HandleConnectionLost;
            _networkService.OnHostMigrating -= HandleHostMigrating;
            _networkService.OnReconnected -= HandleReconnected;
            _networkService.OnReconnectFailed -= HandleReconnectFailed;
        }

        if (_afkService != null)
        {
            _afkService.OnAfkDetected -= HandleAfkDetected;
            _afkService.OnAfkCancelled -= HandleAfkCancelled;
        }
    }
}