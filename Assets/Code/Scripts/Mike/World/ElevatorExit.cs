using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine;
using PurrNet;
using System;
using System.Collections;

[RequireComponent(typeof(AudioSource), typeof(Animator))]
public class ElevatorExit : LevelExitPoint
{
    [Serializable] protected struct InidicationMessage
    {
        public Color indicationColor;
        public Sprite indicationSprite;
    }

    [SerializeField, Header("Animation Events")] private UnityEvent OnFullyClosed;
    [SerializeField] private UnityEvent OnFullyOpened, OnStartOpen;
    [SerializeField] private Renderer[] anomalyColorIndicators;
    [SerializeField] private Image anomalyImage;
    [SerializeField] private InidicationMessage anomalyMessage, safeMessage;

    [SerializeField] private Renderer[] avatars;
    [SerializeField] private GameObject ornament;
    [SerializeField] private Material avatarGreenMat, avatarRedMat;

    [SerializeField] private bool openOnStart;
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private Animator anim;

    [Header("Audio")]
    [SerializeField] private AudioClip openClip;
    [SerializeField] private AudioClip closeClip;

    // Longest hold when this machine already shows the next map but the host's go-ahead never came.
    // Without a map the doors stay closed: they never open onto empty space.
    private const float MaxDoorHoldSeconds = 60f;
    private Coroutine doorHoldRoutine;
    private float speedBeforeHold = 1f;

    protected override void Awake()
    {
        base.Awake();
        bHasAnomaly.onChanged += UpdateAnomalyIndicators;

        UpdateAvatarCount(0, null);
        SessionEvents.OnPlayerJoined += UpdateAvatarCount;
        SessionEvents.OnPlayerLeft += UpdateAvatarCount;
        OnPlayersChanged.AddListener(UpdateAvatarColors);
        OnActivateExit.AddListener(ApplyShake);
    }

    private void ApplyShake(bool _)
    {
        var body = PlayerBody.localPlayerBody;
        if (!body) return;

        OnFullyClosed.ListenOnce(body.CamShake.StartShake);
        OnStartOpen.ListenOnce(body.CamShake.StopShake);
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        SessionEvents.OnPlayerJoined -= UpdateAvatarCount;
        SessionEvents.OnPlayerLeft -= UpdateAvatarCount;
        OnPlayersChanged.RemoveListener(UpdateAvatarColors);
    }

    protected override void OnSpawned(bool asServer)
    {
        base.OnSpawned(asServer);
        if (asServer) return;

        if (anim == null) anim = GetComponent<Animator>();
        if (audioSource == null) audioSource = GetComponent<AudioSource>();
        UpdateAnomalyIndicators(bHasAnomaly);

        if (openOnStart && gameObject.activeInHierarchy) StartCoroutine(InitialOpenDoors());
    }
    private IEnumerator InitialOpenDoors()
    {
        if(GameManager.Instance != null && GameManager.Instance.AnomalyManager != null)
        {
            // wait for the map to spawn
            yield return new WaitUntil(() => GameManager.Instance.AnomalyManager.ActiveMap != null);
        }

        OpenDoors();
    }
    private void UpdateAvatarColors(bool isReady)
    {
        for (int i = 0; i < NetworkManager.main.playerCount; i++) avatars[i].material = i < playersInArea.Count ? avatarGreenMat : avatarRedMat;
    }
    private void UpdateAvatarCount(ulong steamID, string displayName)
    {
        ornament.SetActive(true);
        foreach (Renderer avatar in avatars) avatar.gameObject.SetActive(false);
        if (NetworkManager.main == null || NetworkManager.main.playerCount <= 1) return;
        for (int i = 0; i < NetworkManager.main.playerCount; i++)
        {
            avatars[i].gameObject.SetActive(true);
            ornament.SetActive(false);
        }
    }

    private void UpdateAnomalyIndicators(bool hasAnomaly)
    {
        InidicationMessage indication = hasAnomaly? anomalyMessage : safeMessage;
        foreach (Renderer indicator in anomalyColorIndicators)
        {
            indicator.material.color = indication.indicationColor;
        }

        if (anomalyImage)
        {
            anomalyImage.sprite = indication.indicationSprite;
            anomalyImage.color = indication.indicationColor;
        }
    }

    [ContextMenu("Open Doors")]
    public void OpenDoors()
    {
        anim.SetTrigger("Open");
        audioSource.Stop();

        if(openClip)
        audioSource.PlayOneShot(openClip);
    }

    [ContextMenu("Close Doors")]
    public void CloseDoors()
    {
        anim.SetTrigger("Close");
        audioSource.Stop();

        if(closeClip)
        audioSource.PlayOneShot(closeClip);
    }
    public void AnimEvent_FullyOpened() => OnFullyOpened?.Invoke();
    public void AnimEvent_FullyClosed() => OnFullyClosed?.Invoke();
    // Why: the Full Loop clip starts opening the doors ~12.9 s after the press on every machine, and the
    // Open clip at the start of a game, whether or not the players have the next map. A slow PC was left
    // behind, and its doors opened onto nothing. Hold them closed (the ride keeps shaking) until the host
    // says every player shows the new room and this machine shows it too.
    // Only in gameplay: the lobby and tutorial have no GameManager.
    public void AnimEvent_OnStartOpen()
    {
        if (MustHoldDoors())
        {
            if (doorHoldRoutine == null) doorHoldRoutine = StartCoroutine(HoldDoors());
            return;
        }

        OnStartOpen?.Invoke();
    }

    private static bool MustHoldDoors() => GameManager.Instance != null && !GameManager.Instance.CanOpenDoors;

    // Why: between two map scenes this machine has no floor outside the elevator.
    private static bool HasMapHere() => GameManager.Instance != null && GameManager.Instance.AnomalyManager != null
        && GameManager.Instance.AnomalyManager.ActiveMap != null;

    private IEnumerator HoldDoors()
    {
        speedBeforeHold = anim.speed > 0f ? anim.speed : 1f;
        anim.speed = 0f;

        float giveUpAt = Time.unscaledTime + MaxDoorHoldSeconds;
        bool warnedNoMap = false;
        while (MustHoldDoors())
        {
            if (Time.unscaledTime >= giveUpAt)
            {
                // Why: a lost go-ahead must not keep the doors shut forever, but they never open onto empty space.
                if (HasMapHere())
                {
                    Debug.LogWarning($"[ElevatorExit] {name}: no go-ahead from the host within {MaxDoorHoldSeconds} s. Opening the doors.");
                    break;
                }

                if (!warnedNoMap)
                {
                    Debug.LogWarning($"[ElevatorExit] {name}: the next map did not appear within {MaxDoorHoldSeconds} s. Keeping the doors closed until it does.");
                    warnedNoMap = true;
                }
            }

            yield return null;
        }

        ReleaseDoorHold();
        OnStartOpen?.Invoke();
    }

    private void ReleaseDoorHold()
    {
        anim.speed = speedBeforeHold;
        doorHoldRoutine = null;
    }

    // Why: disabling the object stops the hold coroutine; never leave the Animator frozen.
    private void OnDisable()
    {
        if (doorHoldRoutine != null) ReleaseDoorHold();
    }
}