using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Runs the credits scene: starts the music, plays the roll, lets the player skip, and ends the scene.
/// Music and the black fade come from the persistent managers that Bootstrap creates; when the scene
/// is played on its own they don't exist, and the credits still run without them.
/// </summary>
public class CreditsController : MonoBehaviour
{
    [SerializeField] private CreditsRoll roll;
    [SerializeField, Tooltip("Leave empty until the credits track is ready.")]
    private AudioClip creditsMusic;

    private bool isEnding;

    private void OnEnable()
    {
        InputBridge.Actions.UI.Cancel.started += OnSkipPressed;
        // Esc is bound to Global/Toggle UI in IA_Global, not to UI/Cancel, so we listen to both
        InputBridge.Actions.Global.ToggleUI.started += OnSkipPressed;
    }

    private void OnDisable()
    {
        InputBridge.Actions.UI.Cancel.started -= OnSkipPressed;
        InputBridge.Actions.Global.ToggleUI.started -= OnSkipPressed;
    }

    private IEnumerator Start()
    {
        // the credits may be opened from a scene that left the Player map active, and UI/Cancel lives on the UI map
        InputBridge.SetContext(InputBridge.InputContext.UI);

        if (creditsMusic != null && AudioManager.Instance != null)
        {
            AudioManager.Instance.CrossFadeMusic(creditsMusic);
        }

        yield return roll.Play();
        EndCredits();
    }

    private void OnSkipPressed(InputAction.CallbackContext context) => EndCredits();

    private void EndCredits()
    {
        // skipping and the roll finishing can both land here, but the scene must only end once
        if (isEnding) return;
        isEnding = true;

        StartCoroutine(EndCreditsRoutine());
    }

    private IEnumerator EndCreditsRoutine()
    {
        if (AudioManager.Instance != null)
        {
            // a null clip means "fade out and stay silent"
            AudioManager.Instance.FadeOutMusic(null);
        }

        if (BlackFadeManager.Instance != null)
        {
            BlackFadeManager.Instance.FadeIn();
            yield return new WaitForSeconds(BlackFadeManager.Instance.TransitionTime);
        }

        // TODO: return to the main menu here once the Credits button exists in the menu
        Debug.Log("[CreditsController] Credits ended. Returning to the main menu is not hooked up yet.");
    }
}
