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

    // Longest time the doors stay closed waiting for the next map on this machine.
    private const float MaxDoorHoldSeconds = 20f;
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
    // Why: the Full Loop clip starts opening the doors ~12.9 s after the press on every machine,
    // whether or not that machine has the next map yet. On a slow PC the doors opened onto nothing.
    // Hold them closed (the ride keeps shaking) until this machine shows the new map, at most
    // MaxDoorHoldSeconds. Only during a gameplay map change: the lobby and tutorial have no GameManager.
    public void AnimEvent_OnStartOpen()
    {
        if (IsWaitingForMap())
        {
            if (doorHoldRoutine == null) doorHoldRoutine = StartCoroutine(HoldDoorsForMap());
            return;
        }

        OnStartOpen?.Invoke();
    }

    private static bool IsWaitingForMap() => GameManager.Instance != null && GameManager.Instance.IsWaitingForMap;

    private IEnumerator HoldDoorsForMap()
    {
        speedBeforeHold = anim.speed > 0f ? anim.speed : 1f;
        anim.speed = 0f;

        float giveUpAt = Time.unscaledTime + MaxDoorHoldSeconds;
        while (IsWaitingForMap() && Time.unscaledTime < giveUpAt) yield return null;

        if (IsWaitingForMap()) Debug.LogWarning($"[ElevatorExit] {name}: the next map did not appear within {MaxDoorHoldSeconds} s. Opening the doors anyway.");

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