using System;
using UnityEngine;
using TMPro;
using PurrNet;
using Steamworks;

public class PlayerNameplate : NetworkBehaviour
{
    [SerializeField] private TMP_Text nameText;
    [SerializeField] private GameObject nameplateVisuals;

    /// <summary>
    /// Called by the spawn system or player setup to set the name.
    /// Kept as a public method so the name can be set after the object is created.
    /// </summary>

    private bool listensForVisibility;

    private void Start() {
        ListenForVisibility();
    }

    // Why: StringUTF8, because a plain string param garbles non-Latin names on other screens.
    // EscapeRichText: TMP reads rich text tags in a Steam name; show it as plain text.
    [ObserversRpc(bufferLast: true)]
    public void SetName(StringUTF8 displayName, int colourIndex)
    {
        nameText.text = ChatSanitizer.EscapeRichText(displayName);
        nameText.color = PlayerColour.GetColor(colourIndex);
    }
    
    
    // chose late update to avoid jittering
    private void LateUpdate()
    {
        if (nameplateVisuals == null || !nameplateVisuals.activeSelf) return;
        
        if (PlayerBody.localPlayerBody?.CameraController == null) return;

        // rotate nameplate to face the local player's camera
        transform.LookAt(PlayerBody.localPlayerBody.CameraController.transform);
    }
    
    protected override void OnSpawned(bool asServer) 
    {
        base.OnSpawned(asServer);

        // Why: ownership is known here, so the local player's own plate gets hidden again.
        if (!asServer) ListenForVisibility();

        if (!SteamManager.Initialized) return;
        if (!owner.HasValue) return;

        ulong ownerSteamID = (ulong)owner.Value.id;
        
        SessionData currentSession = SessionManager.Instance?.CurrentSession;
        PlayerSessionInfo? playerInfo = currentSession?.GetPlayer(ownerSteamID);

        if (playerInfo.HasValue)
        {
            nameText.text = ChatSanitizer.EscapeRichText(playerInfo.Value.DisplayName);
            nameText.color = playerInfo.Value.GetPlayerColor();

            if (isOwner && TelemetryManager.Instance != null)
            {
                TelemetryManager.Instance.InitializeWithPlayerName(playerInfo.Value.DisplayName);
            }
        }
    }

    // Why: subscribe once for the object's whole life. nameplateVisuals is this same GameObject, so
    // the old OnEnable/OnDisable pair unsubscribed as soon as /hide names hid it, and typing the
    // command again never reached the hidden plates.
    private void ListenForVisibility() {
        if (TextChatManager.Instance == null) return;

        if (!listensForVisibility)
        {
            TextChatManager.Instance.OnNameplateVisibilityChanged += UpdateVisibility;
            listensForVisibility = true;
        }

        UpdateVisibility(TextChatManager.Instance.isNameplateVisible);
    }

    protected override void OnDestroy() {
        base.OnDestroy();

        if (listensForVisibility && TextChatManager.Instance != null)
        {
            TextChatManager.Instance.OnNameplateVisibilityChanged -= UpdateVisibility;
        }
    }

    private void UpdateVisibility(bool isVisible) {
        // Why: the local player's own plate always stays hidden (see PlayerBody); showing it would
        // float the name in front of the camera.
        nameplateVisuals.SetActive(isVisible && !isOwner);
    }
}
