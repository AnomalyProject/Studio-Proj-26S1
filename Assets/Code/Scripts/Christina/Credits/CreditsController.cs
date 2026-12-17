using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Runs the credits scene: starts the music, the slideshow and the roll, lets the player skip, and returns to the main menu.
/// Music, the black fade and scene loading come from the persistent managers that Bootstrap creates; when the
/// scene is played on its own they don't exist, and the credits still run but stay in this scene when they end.
/// </summary>
public class CreditsController : MonoBehaviour
{
    [SerializeField] private CreditsRoll roll;
    [SerializeField] private CreditsSlideshow slideshow;
    [SerializeField, Tooltip("The credits track. The music sources loop, so keep the roll's Scroll Duration a little shorter than the track, or it restarts before it fades out.")]
    private AudioClip creditsMusic;

    // the pause menu opens whenever the input context switches to UI, so it reads this to stay closed in the credits
    public static bool IsOpen { get; private set; }

    private bool isEnding;

    // statics survive between Play sessions because domain reload is off in the Editor
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetIsOpen() => IsOpen = false;

    private void OnEnable()
    {
        IsOpen = true;
        InputBridge.Actions.UI.Cancel.started += OnSkipPressed;
        // Esc is bound to Global/Toggle UI in IA_Global, not to UI/Cancel, so we listen to both
        InputBridge.Actions.Global.ToggleUI.started += OnSkipPressed;
    }

    private void OnDisable()
    {
        IsOpen = false;
        InputBridge.Actions.UI.Cancel.started -= OnSkipPressed;
        InputBridge.Actions.Global.ToggleUI.started -= OnSkipPressed;
    }

    private IEnumerator Start()
    {
        // the credits may be opened from a scene that left the Player map active, and UI/Cancel lives on the UI map
        InputBridge.SetContext(InputBridge.InputContext.UI);
        // nothing in the credits can be clicked; the main menu shows the cursor again when it loads
        Cursor.visible = false;

        if (BlackFadeManager.Instance != null)
        {
            // the main menu fades to black before it loads this scene
            BlackFadeManager.Instance.FadeOut();
        }

        if (creditsMusic != null && AudioManager.Instance != null)
        {
            AudioManager.Instance.CrossFadeMusic(creditsMusic);
        }

        // the slides share the roll's length, so the black ending lines up with the last line leaving
        slideshow.Play(roll.Duration);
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

        if (SceneLoader.Instance == null)
        {
            Debug.Log("[CreditsController] Credits ended. Play from Bootstrap to return to the main menu.");
            yield break;
        }

        // a music fade that is still running would also fade out the menu music after the menu starts it
        if (AudioManager.Instance != null) AudioManager.Instance.StopMusic();
        SceneLoader.Instance.LoadScene("MainMenu");
    }
}
