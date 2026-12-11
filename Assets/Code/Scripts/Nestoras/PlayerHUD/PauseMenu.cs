using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Nephele Angelopoulou
/// 
/// Pause menu
/// </summary>
public class PauseMenu : MonoBehaviour
{
    private Transform root;
    private Coroutine mainMenuTransitionCoroutine;
    [SerializeField] private Button FocusButton;

    private void Awake() => root = transform.GetChild(0);
    private void OnEnable()
    {
        InputBridge.OnContextChanged += TogglePauseMenu;
        SettingsManager.OnSettingsClosed += HandleFocus;
    }

    private void OnDisable()
    {
        InputBridge.OnContextChanged -= TogglePauseMenu;
        SettingsManager.OnSettingsClosed -= HandleFocus;
    }
    private async void HandleFocus()
    {
        if (!root.gameObject.activeInHierarchy) return;

        await Awaitable.EndOfFrameAsync();
        FocusButton.Select();
    }
    public async void TogglePauseMenu(InputBridge.InputContext context)
    {
        // Disable when in Main Menu or during the credits
        if (MainMenuManager.Instance != null || CreditsController.IsOpen)
        {
            root.gameObject.SetActive(false);
            return;
        }

        // Toggle
        root.gameObject.SetActive(context == InputBridge.InputContext.UI);

        // Make sure the settings page is disabled if Pause Menu is closed
        if (SettingsManager.IsOpen) SettingsManager.Close();

        HandleFocus();
    }
    public void Resume() => InputBridge.SetContext(InputBridge.InputContext.Player);
    public void OpenSettings() => SettingsManager.Open();
    public void BackToMenu()
    {
        if (mainMenuTransitionCoroutine != null) return;
        mainMenuTransitionCoroutine = StartCoroutine(TransitionToMenu());
    }
    private IEnumerator TransitionToMenu()
    {
        BlackFadeManager.Instance?.FadeIn();
        yield return new WaitForSeconds(BlackFadeManager.Instance.TransitionTime);
        SessionModeManager.Instance.ReturnToMenu();
        mainMenuTransitionCoroutine = null;
    }
}
