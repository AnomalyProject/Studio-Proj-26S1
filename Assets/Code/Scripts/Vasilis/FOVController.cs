using System;
using UnityEngine.InputSystem;
using UnityEngine;

public class FOVController : MonoBehaviour
{
    #region Player Preference
    // Why: a narrow view makes some players dizzy, so each player picks their own FOV in the
    // settings (Accessibility tab). Values are Unity's vertical degrees: 60 is the view the game
    // was made with, 90 is about 121 degrees wide on a 16:9 screen.
    public const float MinPreferredFOV = 60f;
    public const float MaxPreferredFOV = 90f;
    private const string PreferredFOVKey = "Field Of View";

    // Why: read on first use (Awake or the settings menu), not in a static initializer, because
    // PlayerPrefs can't be read while Unity is deserializing a MonoBehaviour.
    private static float? preferredFOV;
    public static float PreferredFOV => preferredFOV ??= Mathf.Clamp(PlayerPrefs.GetFloat(PreferredFOVKey, MinPreferredFOV), MinPreferredFOV, MaxPreferredFOV);
    public static event Action<float> OnPreferredFOVChanged;

    public static void SetPreferredFOV(float value)
    {
        preferredFOV = Mathf.Clamp(value, MinPreferredFOV, MaxPreferredFOV);
        PlayerPrefs.SetFloat(PreferredFOVKey, preferredFOV.Value);
        OnPreferredFOVChanged?.Invoke(preferredFOV.Value);
    }
    #endregion

    #region Inspector Configuration
    [Header("Zoom Settings")]
    [SerializeField] private Camera[] affectedCameras;

    [Header("FOV Configuration")]
    // Why: the player's own FOV comes from the settings. These two only set how much the speed
    // boost widens the view: 90 - 60 = +30 on top of the player's FOV.
    [SerializeField] private float defaultFOV = 60f;
    [SerializeField] private float speedBoostFOV = 90f;
    private const float MaxSpeedBoostFOV = 110f;
    private float baseFOV;
    private bool speedBoostActive;

    [Range(0.1f, 1.0f)]
    [SerializeField] private float zoomScale = 0.5f;

    [SerializeField] private float zoomTransitionSpeed = 12f;
    #endregion

    #region Private Fields
    private float targetFOV;
    private bool isZooming;
    #endregion

    #region Unity Lifecycle
    private void Awake()
    {
        if (affectedCameras.Length == 0)
        {
            affectedCameras = GetComponentsInChildren<Camera>();
        }

        UpdateBaseFOV();
        targetFOV = baseFOV;

        foreach (var camera in affectedCameras)
        {
            camera.fieldOfView = baseFOV;
        }
    }

    private void Update()
    {
        CalculateTargetFOV();
        ApplySmoothZoom();
    }

    // Why: a change in the settings, also from the pause menu, applies at once, with the same
    // smooth transition as the zoom.
    private void OnEnable() => OnPreferredFOVChanged += HandlePreferredFOVChanged;
    private void OnDisable() => OnPreferredFOVChanged -= HandlePreferredFOVChanged;
    private void HandlePreferredFOVChanged(float _) => UpdateBaseFOV();
    #endregion

    #region Input Action Callback (Professional Method)

    public void HandleZoom(InputAction.CallbackContext ctx)
    {
        if (ctx.performed)
        {
            isZooming = true;
        }
        else if (ctx.canceled)
        {
            isZooming = false;
        }
    }
    #endregion

    #region Zoom Logic
    private void CalculateTargetFOV()
    {
        targetFOV = isZooming ? (baseFOV * zoomScale) : baseFOV;
    }

    private void ApplySmoothZoom()
    {
        if (affectedCameras.Length == 0) return;
        foreach (var camera in affectedCameras)
        {
            camera.fieldOfView = Mathf.Lerp(camera.fieldOfView, targetFOV, zoomTransitionSpeed * Time.deltaTime);
        }
    }

    public void SetSpeedBoost(bool isActive)
    {
        speedBoostActive = isActive;
        UpdateBaseFOV();
    }

    // Why: the boost keeps its old jump on top of the player's own FOV, but stops at 110 so a
    // wide setting doesn't turn into a fisheye view while boosted.
    private void UpdateBaseFOV() => baseFOV = speedBoostActive
        ? Mathf.Min(PreferredFOV + (speedBoostFOV - defaultFOV), MaxSpeedBoostFOV)
        : PreferredFOV;
    #endregion
}