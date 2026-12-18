using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public class SettingsManager : MonoBehaviour
{
    // Singleton reference
    public static SettingsManager Instance { get; private set; }

    private bool Initialized; // for running pieces of code ONLY after everything is initialized 
    TMP_Dropdown[] allDropdowns;

    // Events
    public static event Action OnSettingsOpened;
    public static event Action OnSettingsClosed;

    [Header("Categories")]
    [SerializeField] RectTransform CategoryHolderTransform; // holds all category tabs
    [SerializeField] Vector2[] CatHolderSizeDeltas; // resize holder whenever category changes
    [SerializeField] GameObject[] Categories, CategoryButtonsOutline; // Category tabs & filter button outlines
    [SerializeField] int selectedCategory = -1; // -1 = all categories. Then specific category index goes like 0, 1, 2 etc
    private float[] categoryYPositions;

    [Header("World References")]
    [SerializeField] Canvas settingsCanvas;
    [SerializeField] GameObject firstSelectedElement;
    private Vector3 WorldPosition, WorldEulerAngles, WorldScale;
    public Vector2 WorldAnchorMin, WorldAnchorMax, WorldAnchoredPosition, WorldSizeDelta, WorldPivot;
    private bool capturedTransform;

    [Header("Settings Controls References")]
    // Audio
    [SerializeField] Slider masterVolumeSlider;
    [SerializeField] Slider musicVolumeSlider;
    [SerializeField] Slider SFXVolumeSlider;
    [SerializeField] Slider UIVolumeSlider;

    // Graphics
    [SerializeField] TMP_Dropdown resolutionDropdown;
    [SerializeField] Scrollbar resolutionScrollbar;
    [SerializeField] TMP_Dropdown qualityDropdown;
    [SerializeField] Toggle vSyncToggle;
    [SerializeField] Toggle fullscreenToggle;
    // Why: frame cap used while V-Sync is off. Its options come from frameCapOptions.
    [SerializeField] TMP_Dropdown frameCapDropdown;

    // Controls
    [SerializeField] Slider lookSensitivitySlider;
    [SerializeField] Toggle invertLookXToggle, invertLookYToggle;

    // Accessibility
    [SerializeField] Slider fieldOfViewSlider;
    [SerializeField] TMP_Text fieldOfViewLabel;

    //------------------------------------------------------------//

    // Saveable variables: 

    // Audio
    private float masterVolume = 1.0f, musicVolume = 0.5f, SFXVolume = 1.0f, UIVolume = 1.0f;

    // Graphics 
    private int resolutionValue, qualityValue;
    private bool vSync, fullscreen;

    // Why: with V-Sync off nothing limited the frame rate, so menus ran as fast as the GPU could.
    // -1 means no cap. The default, index 3, is 144 FPS.
    private static readonly int[] frameCapOptions = { 30, 60, 120, 144, 240, -1 };
    private const int DefaultFrameCapIndex = 3;
    private const string FrameCapKey = "FrameCap";
    private int frameCapIndex = DefaultFrameCapIndex;

    // Why: dropdown indices must always point into the same array. Screen.resolutions can change
    // at runtime (monitor or driver change), so it is read once per initialization.
    private Resolution[] availableResolutions = Array.Empty<Resolution>();

    // Why: save the mode itself, not an index, so the setting survives a different display.
    private const string ResolutionWidthKey = "Resolution Width";
    private const string ResolutionHeightKey = "Resolution Height";
    private const string ResolutionRefreshKey = "Resolution Refresh Rate";
    private const string LegacyResolutionIndexKey = "Resolution";

    //------------------------------------------------------------//

    private void Awake()
    {
        // singleton
        if (Instance != null)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        allDropdowns = GetComponentsInChildren<TMP_Dropdown>(true);

        DontDestroyOnLoad(gameObject);
    }

    // Why: subscribe once for the object's lifetime. The handlers were added on every UI context
    // event and removed one copy at a time, so copies could pile up and one RB press skip two tabs.
    private void OnEnable()
    {
        InputBridge.Actions.UI.Next.started += OnNext;
        InputBridge.Actions.UI.Previous.started += OnPrevious;
        InputBridge.Actions.UI.Cancel.started += OnCancel;
    }

    private void OnDisable()
    {
        InputBridge.Actions.UI.Next.started -= OnNext;
        InputBridge.Actions.UI.Previous.started -= OnPrevious;
        InputBridge.Actions.UI.Cancel.started -= OnCancel;
    }

    // Why: replaces the old context subscription. Only the live instance reacts, only while the
    // settings are open and UI is the active input context.
    private bool CanHandleUIInput() =>
        Instance == this &&
        settingsCanvas.gameObject.activeInHierarchy &&
        InputBridge.CurrentContext == InputBridge.InputContext.UI;

    private void OnCancel(InputAction.CallbackContext context)
    {
        if (!CanHandleUIInput() || allDropdowns.Any(d => d.IsExpanded)) return;
        Close();
    }

    private void Start()
    {
        // initialization happens on Start() because it depends on other Systems to be singleton first like the AudioManager
        Close();
        InitializeSettings();
    }

    #region Initializations
    public void InitializeSettings()
    {
        // Why: steps ran in sequence, so one exception (e.g. a stale resolution index) skipped every
        // later step and quality, vSync, fullscreen, controls and accessibility were never applied.
        RunInitStep(InitializeCategories);
        RunInitStep(InitializeAudio);
        RunInitStep(InitializeResolution);
        RunInitStep(InitializeQuality);
        RunInitStep(InitializeVSync);
        // Why: the frame cap depends on the V-Sync value, so it runs right after it.
        RunInitStep(InitializeFrameCap);
        RunInitStep(InitializeFullscreen);
        RunInitStep(InitializeControls);
        RunInitStep(InitializeAccessibility);

        Initialized = true;
    }

    // Why: log the failure with its stack trace but keep going, so one bad setting can't block the rest.
    private void RunInitStep(Action step)
    {
        try { step(); }
        catch (Exception e) { Debug.LogException(e, this); }
    }

    void InitializeCategories()
    {
        categoryYPositions = new float[Categories.Length];
        for (int i = 0; i < Categories.Length; i++)
        {
            categoryYPositions[i] = Categories[i].transform.localPosition.y; // store y position for later repositioning
        }

        SelectCategory(-1); // enable all
    }

    void InitializeAudio()
    {
        // Get any saved data
        if (PlayerPrefs.HasKey("Master Volume")) masterVolume = PlayerPrefs.GetFloat("Master Volume");
        if (PlayerPrefs.HasKey("Music Volume")) musicVolume = PlayerPrefs.GetFloat("Music Volume");
        if (PlayerPrefs.HasKey("SFX Volume")) SFXVolume = PlayerPrefs.GetFloat("SFX Volume");
        if (PlayerPrefs.HasKey("UI Volume")) UIVolume = PlayerPrefs.GetFloat("UI Volume");

        // Why: slider.value fires OnValueChanged only when the value changes, so a saved value equal
        // to the slider's starting value never reached the mixer (a saved Master 0.1 played at full
        // volume). Set the sliders silently and apply every value directly.
        masterVolumeSlider.SetValueWithoutNotify(masterVolume);
        musicVolumeSlider.SetValueWithoutNotify(musicVolume);
        SFXVolumeSlider.SetValueWithoutNotify(SFXVolume);
        UIVolumeSlider.SetValueWithoutNotify(UIVolume);

        OnMasterVolumeChanged(masterVolume);
        OnMusicVolumeChanged(musicVolume);
        OnSFXVolumeChanged(SFXVolume);
        OnUIVolumeChanged(UIVolume);
    }

    void InitializeResolution()
    {
        availableResolutions = Screen.resolutions;

        List<string> options = new List<string>(availableResolutions.Length);
        foreach (Resolution r in availableResolutions)
            options.Add($"{r.width} x {r.height} @ {r.refreshRateRatio.value:F0}Hz");

        resolutionDropdown.ClearOptions();
        resolutionDropdown.AddOptions(options);
        if (availableResolutions.Length == 0) return;

        // Why: an index saved on another monitor can be out of range here. Read the saved mode
        // and pick the closest supported mode. Drop the old index key.
        // Why: with no saved mode yet (first launch after this change), keep the size the game runs at.
        // Unity restores it from the last session, while Screen.currentResolution is the desktop size
        // in windowed and Fullscreen Window mode and would undo a smaller or windowed choice.
        int width = PlayerPrefs.GetInt(ResolutionWidthKey, Screen.width);
        int height = PlayerPrefs.GetInt(ResolutionHeightKey, Screen.height);
        double refresh = PlayerPrefs.GetFloat(ResolutionRefreshKey, (float)Screen.currentResolution.refreshRateRatio.value);
        PlayerPrefs.DeleteKey(LegacyResolutionIndexKey);

        int index = FindClosestResolutionIndex(width, height, refresh);
        resolutionDropdown.SetValueWithoutNotify(index);
        resolutionDropdown.RefreshShownValue();
        OnResolutionChanged(index);
    }

    // Why: size difference dominates; refresh rate only breaks ties between modes of the same size.
    private int FindClosestResolutionIndex(int width, int height, double refreshRate)
    {
        int bestIndex = availableResolutions.Length - 1;
        double bestScore = double.MaxValue;

        for (int i = 0; i < availableResolutions.Length; i++)
        {
            Resolution r = availableResolutions[i];

            // Why: a refresh rate can come back as 0/0 (NaN), as in the Editor outside Play mode. A NaN
            // score never wins, so the last mode would always be picked; such a rate is left out of the score.
            double rateDifference = Math.Abs(r.refreshRateRatio.value - refreshRate);
            if (double.IsNaN(rateDifference) || double.IsInfinity(rateDifference)) rateDifference = 0;

            double score = Math.Abs(r.width - width) + Math.Abs(r.height - height) + rateDifference / 1000.0;

            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    void InitializeQuality()
    {
        // Why: a saved quality index can also be out of range if quality levels change between versions.
        int saved = PlayerPrefs.GetInt("Quality", qualityDropdown.value);
        qualityValue = Mathf.Clamp(saved, 0, QualitySettings.names.Length - 1);
        qualityDropdown.value = qualityValue;
        qualityDropdown.RefreshShownValue();

        OnQualityChanged(qualityValue);
    }

    void InitializeVSync()
    {
        // Why: on by default. A first launch with V-Sync off and no frame cap rendered as many
        // frames as the GPU could. Players who already saved a choice keep it.
        vSync = GetBoolPref("V-Sync", true);
        vSyncToggle.isOn = vSync;
        ToggleVSync(vSync);
    }

    // Why: restores the saved cap. The options are built from frameCapOptions, so the list and the
    // values can't disagree; an index saved by another version is clamped into range.
    void InitializeFrameCap()
    {
        frameCapDropdown.ClearOptions();
        frameCapDropdown.AddOptions(frameCapOptions.Select(fps => fps > 0 ? fps.ToString() : "Unlimited").ToList());
        frameCapIndex = Mathf.Clamp(PlayerPrefs.GetInt(FrameCapKey, DefaultFrameCapIndex), 0, frameCapOptions.Length - 1);
        frameCapDropdown.SetValueWithoutNotify(frameCapIndex);
        frameCapDropdown.RefreshShownValue();
        ApplyFrameLimit();
    }

    void InitializeFullscreen()
    {
        fullscreen = GetBoolPref("Fullscreen", true);
        fullscreenToggle.isOn = fullscreen;
        ToggleFullscreen(fullscreen);
    }

    // Why: bool.Parse throws on a missing or corrupt value; TryParse falls back to the default.
    private static bool GetBoolPref(string key, bool defaultValue) =>
        bool.TryParse(PlayerPrefs.GetString(key, defaultValue.ToString()), out bool value) ? value : defaultValue;

    void InitializeControls()
    {
        // Initialize Look Sensitivity
        lookSensitivitySlider.value = InputBridge.Sensitivity;
        
        // Initialize Invert Look
        invertLookXToggle.isOn = InputBridge.invertX;
        invertLookYToggle.isOn = InputBridge.invertY;
    }

    void InitializeAccessibility()
    {
        // Field of View
        // Why: the range lives in FOVController, so the slider and the camera can't disagree.
        // Without notify, so opening the menu doesn't save the value again.
        fieldOfViewSlider.minValue = FOVController.MinPreferredFOV;
        fieldOfViewSlider.maxValue = FOVController.MaxPreferredFOV;
        fieldOfViewSlider.wholeNumbers = true;
        fieldOfViewSlider.SetValueWithoutNotify(FOVController.PreferredFOV);
        UpdateFieldOfViewLabel(FOVController.PreferredFOV);
    }
    #endregion

    // Static method, opens canvas, SettingsManager.Open()
    public static void Open()
    {
        Instance?.settingsCanvas.gameObject.SetActive(true);
        IsOpen = true;
        EventSystem.current.SetSelectedGameObject(Instance.firstSelectedElement);
        OnSettingsOpened?.Invoke();

        if (Instance.Initialized)
        {
            Instance?.SelectCategory(0); // selects first category
        }
        else
        {
            Instance?.InitializeSettings();
        }
    }

    // Static method, closes canvas, SettingsManager.Close()
    public static void Close()
    {
        bool wasOpen = IsOpen;

        Instance?.settingsCanvas.gameObject.SetActive(false);
        IsOpen = false;
        EventSystem.current.SetSelectedGameObject(null);
        OnSettingsClosed?.Invoke();

        if (Instance.Initialized)
        {
            Instance.SelectCategory(0);
        }

        // Why: Unity writes PlayerPrefs to disk only on a clean quit, so after a crash or a killed
        // process the changed settings were lost. Save once when the open menu closes.
        if (wasOpen) PlayerPrefs.Save();
    }

    public static bool IsOpen { get; private set; }

    public void SwitchCanvasMode(RenderMode renderMode)
    {
        settingsCanvas.renderMode = renderMode;

        if (renderMode == RenderMode.WorldSpace)
        {
            // restore settings canvas world transform
            RectTransform worldTransform = settingsCanvas.GetComponent<RectTransform>();

            worldTransform.anchorMin = WorldAnchorMin;
            worldTransform.anchorMax = WorldAnchorMax;
            worldTransform.anchoredPosition = WorldAnchoredPosition;
            worldTransform.sizeDelta = WorldSizeDelta;
            worldTransform.pivot = WorldPivot;

            worldTransform.position = WorldPosition;
            worldTransform.eulerAngles = WorldEulerAngles;
            worldTransform.localScale = WorldScale;
        }
    }

    public void CaptureWorldTransform()
    {
        if (capturedTransform) return;
        
        capturedTransform = true;

        RectTransform worldTransform = settingsCanvas.GetComponent<RectTransform>();

        WorldAnchorMin = worldTransform.anchorMin;
        WorldAnchorMax = worldTransform.anchorMax;
        WorldAnchoredPosition = worldTransform.anchoredPosition;
        WorldSizeDelta = worldTransform.sizeDelta;
        WorldPivot = worldTransform.pivot;

        WorldPosition = worldTransform.position;
        WorldEulerAngles = worldTransform.eulerAngles;
        WorldScale = worldTransform.localScale;
    }

    // filters and shows a specific category
    public void SelectCategory(int index)
    {
        if (!settingsCanvas.gameObject.activeInHierarchy) return;

        selectedCategory = index;

        // resize holder so there's no dead scroll space for each category
        CategoryHolderTransform.sizeDelta = CatHolderSizeDeltas[selectedCategory + 1];

        foreach (GameObject cat in Categories)
        {
            cat?.SetActive(false);
        }
        Categories[selectedCategory]?.SetActive(true);

        // move our category to the top
        Categories[selectedCategory].transform.localPosition = new Vector3(Categories[selectedCategory].transform.localPosition.x, categoryYPositions[0], 0);

        // category buttons outline
        foreach (GameObject btn in CategoryButtonsOutline)
        {
            btn?.SetActive(false);
        }

        GameObject correctOutline = CategoryButtonsOutline[selectedCategory + 1];
        correctOutline?.SetActive(true);
        EventSystem.current.SetSelectedGameObject(correctOutline?.transform.parent.gameObject);
    }

    private void OnNext(InputAction.CallbackContext ctx)
    {
        // Why: the handler stays subscribed, so it checks the state itself.
        if (!ctx.started || !CanHandleUIInput()) return;
        NextCategory();
    }

    private void OnPrevious(InputAction.CallbackContext ctx)
    {
        // Why: same check as OnNext.
        if (!ctx.started || !CanHandleUIInput()) return;
        PreviousCategory();
    }

    public void NextCategory()
    {
        int index = selectedCategory == Categories.Length - 1 ? 0 : selectedCategory + 1;
        SelectCategory(index);
    }
    public void PreviousCategory() => SelectCategory(selectedCategory - 1 < 0 ? Categories.Length - 1 : selectedCategory - 1);

    //------------------------------------------------------------//

    #region Options Change Methods

    // Audio
    public void OnMasterVolumeChanged(float value)
    {
        masterVolume = Mathf.Clamp01(value);

        AudioManager.Instance.Volume(AudioManager.AudioChannel.Master, masterVolume);

        PlayerPrefs.SetFloat("Master Volume", masterVolume); // save linear value so we can call the method with it
    }

    public void OnMusicVolumeChanged(float value)
    {
        musicVolume = Mathf.Clamp01(value);

        AudioManager.Instance.Volume(AudioManager.AudioChannel.Music, musicVolume);

        PlayerPrefs.SetFloat("Music Volume", musicVolume); // save linear value so we can call the method with it
    }

    public void OnSFXVolumeChanged(float value)
    {
        SFXVolume = Mathf.Clamp01(value);

        AudioManager.Instance.Volume(AudioManager.AudioChannel.SFX, SFXVolume);

        PlayerPrefs.SetFloat("SFX Volume", SFXVolume); // save linear value so we can call the method with it
    }

    public void OnUIVolumeChanged(float value)
    {
        UIVolume = Mathf.Clamp01(value);

        AudioManager.Instance.Volume(AudioManager.AudioChannel.UI, UIVolume);

        PlayerPrefs.SetFloat("UI Volume", UIVolume); // save linear value so we can call the method with it
    }

    //------------------------------------------------------------//
    // Graphics
    public void OnResolutionChanged(int value)
    {
        if (availableResolutions.Length == 0) return;

        // Why: the dropdown can still pass a stale index; clamp instead of throwing IndexOutOfRangeException.
        resolutionValue = Mathf.Clamp(value, 0, availableResolutions.Length - 1);
        Resolution selectedResolution = availableResolutions[resolutionValue];
        Debug.Log($"[SettingsManager] Resolution changed to {selectedResolution.width}x{selectedResolution.height}");
        Screen.SetResolution(selectedResolution.width, selectedResolution.height, Screen.fullScreenMode, selectedResolution.refreshRateRatio);

        // Why: save the mode, not the index, so the choice survives a monitor or driver change.
        PlayerPrefs.SetInt(ResolutionWidthKey, selectedResolution.width);
        PlayerPrefs.SetInt(ResolutionHeightKey, selectedResolution.height);
        PlayerPrefs.SetFloat(ResolutionRefreshKey, (float)selectedResolution.refreshRateRatio.value);
    }

    public void OnQualityChanged(int value)
    {
        qualityValue = value;
        QualitySettings.SetQualityLevel(qualityValue, true);
        // Why: SetQualityLevel loads the level's own V-Sync value (1 in the file, and the vSyncCount
        // setter writes into the active level), so a quality change turned V-Sync on or off behind
        // the toggle. Re-apply the player's choice.
        ApplyFrameLimit();
        Debug.Log($"[SettingsManager] Quality changed to {QualitySettings.names[qualityValue]}");
        PlayerPrefs.SetInt("Quality", qualityValue);
    }

    public void ToggleVSync(bool value)
    {
        vSync = value;

        Debug.Log($"[SettingsManager] V-Sync changed to {vSync}");

        // Why: V-Sync and the frame cap are set together, in one place.
        ApplyFrameLimit();

        PlayerPrefs.SetString("V-Sync", vSync.ToString());
    }

    // Why: called by the Frame Cap dropdown (On Value Changed, dynamic int).
    public void OnFrameCapChanged(int index)
    {
        frameCapIndex = Mathf.Clamp(index, 0, frameCapOptions.Length - 1);
        Debug.Log($"[SettingsManager] Frame cap changed to {frameCapOptions[frameCapIndex]}");
        ApplyFrameLimit();
        PlayerPrefs.SetInt(FrameCapKey, frameCapIndex);
    }

    // Why: with V-Sync on the display paces the frames and Unity ignores targetFrameRate on desktop,
    // so the cap applies only with V-Sync off. The dropdown is greyed out meanwhile.
    private void ApplyFrameLimit()
    {
        QualitySettings.vSyncCount = vSync ? 1 : 0;
        Application.targetFrameRate = vSync ? -1 : frameCapOptions[frameCapIndex];

        if (frameCapDropdown == null) return;
        frameCapDropdown.interactable = !vSync;
        UpdateFrameCapNavigation();
    }

    // Why: the main menu gives these rows explicit gamepad links (V-Sync down to Full Screen).
    // Route them through Frame Cap only while it can be used, so the selection never lands on a
    // greyed-out control. Automatic navigation skips it by itself.
    private void UpdateFrameCapNavigation()
    {
        bool capUsable = frameCapDropdown.interactable;

        Navigation nav = vSyncToggle.navigation;
        if (nav.mode == Navigation.Mode.Explicit)
        {
            nav.selectOnDown = capUsable ? frameCapDropdown : fullscreenToggle;
            vSyncToggle.navigation = nav;
        }

        nav = fullscreenToggle.navigation;
        if (nav.mode == Navigation.Mode.Explicit)
        {
            nav.selectOnUp = capUsable ? frameCapDropdown : vSyncToggle;
            fullscreenToggle.navigation = nav;
        }
    }

    public void ToggleFullscreen(bool value)
    {
        fullscreen = value;

        Debug.Log($"[SettingsManager] Fullscreen changed to {fullscreen}");

        Screen.fullScreen = fullscreen;

        PlayerPrefs.SetString("Fullscreen", fullscreen.ToString());
    }

    //------------------------------------------------------------//
    // Controls
    public void OnLookSensitivityChanged(float value)
    {
        Debug.Log($"[SettingsManager] Look Sensitivity changed to {value}");
        InputBridge.ChangeSensitivity(value);
    }

    public void ToggleInvertXLook(bool value)
    {
        Debug.Log($"[SettingsManager] Invert Look X changed to {value}");
        InputBridge.ChangeInvertX(value);
    }

    public void ToggleInvertYLook(bool value)
    {
        Debug.Log($"[SettingsManager] Invert Look Y changed to {value}");
        InputBridge.ChangeInvertY(value);
    }

    //------------------------------------------------------------//
    // Accessibility
    public void OnFieldOfViewChanged(float value)
    {
        Debug.Log($"[SettingsManager] Field of View changed to {value}");
        FOVController.SetPreferredFOV(value);
        UpdateFieldOfViewLabel(value);
    }

    private void UpdateFieldOfViewLabel(float value) => fieldOfViewLabel.text = $"Field of View: {value:0}";
    #endregion
}
