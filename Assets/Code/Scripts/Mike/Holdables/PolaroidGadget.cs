using PurrNet;
using System.Collections.Generic;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.UI;

public class PolaroidGadget : PlayerItem, IInteractable<PlayerBody>
{
    #region Metadata Keys
    public static readonly string PICTURE_META_KEY = "Picture";
    const string CHARGES_META_KEY = "Charges";
    #endregion

    #region Serialized Fields
    [SerializeField] private int totalCharges = 4;
    [SerializeField, Min(.1f)] private float cooldownSeconds = 1;
    [SerializeField] private ItemData pictureItemData;
    [SerializeField] private Vector2Int textureSize = new(256, 256);
    [SerializeField, Range(0, 100)] private int textureQuality = 50;
    [SerializeField] private RawImage previewDisplay;
    [SerializeField] private TextMeshProUGUI chargeDisplay;
    [SerializeField] private Camera previewCamera;
    [SerializeField] private Light flash;
    [SerializeField, Min(.1f)] private float flashLifetime = .2f;
    // Why: the viewfinder does not need a render every frame. 15 renders per second look
    // smooth and cost about a quarter of one render per frame at 60 FPS.
    [SerializeField, Min(1f)] private float previewFps = 15f;
    [SerializeField] private UnityEvent OnPictureTaken;
    #endregion

    SyncVar<int> remainingCharges = new SyncVar<int>(-1, ownerAuth: false);
    private RenderTexture _renderTexture;
    private float currentCooldown;
    // Why: unscaled time of the next allowed preview render.
    private float nextPreviewRenderTime;

    #region Unity Lifecycle
    private void OnEnable()
    {
        // Why: no RenderTexture or camera unless UpdatePreview allows it. Remote copies of this
        // item stay active (PurrNet does not sync SetActive), so OnEnable also runs on every
        // other machine, and there UpdatePreview keeps the camera off.
        flash.enabled = false;
        // Why: queue the first preview render in the frame the owner equips the item, so the
        // viewfinder does not wait for the next Update. The timer goes back to 0 afterwards, so
        // the next Update queues a render as well, in case this runs after this frame's render.
        nextPreviewRenderTime = 0f;
        UpdatePreview();
        nextPreviewRenderTime = 0f;
    }
    private void OnDisable()
    {
        previewCamera.targetTexture = null;
        // Why: the texture exists only on the owner, and only after the first preview frame.
        if (_renderTexture != null)
        {
            _renderTexture.Release();
            Destroy(_renderTexture);
            _renderTexture = null;
        }
        CancelInvoke(nameof(CloseFlash));
    }
    private void Update()
    {
        // Why: decides every frame whether the preview camera renders (owner only, previewFps).
        UpdatePreview();

        if (currentCooldown <= 0) return;
        currentCooldown -= Time.deltaTime;
    }
    protected override void OnSpawned(bool asServer)
    {
        base.OnSpawned(asServer);

        if(!asServer && isOwner)
        {
            remainingCharges.onChanged += HandleChargesChangedVisuals;
            HandleChargesChangedVisuals(remainingCharges.value);
        }

        if (!asServer) return;

        remainingCharges.value = GetMeta<int>(CHARGES_META_KEY, totalCharges);
        remainingCharges.onChanged += (value) =>
        {
            SetMeta_Server(CHARGES_META_KEY, value);
        };
    }
    #endregion

    #region Interaction
    public Task<bool> CanInteract(PlayerBody interactor)
    {
        bool requirementsMet = interactor.Inventory.EmptySlots > 0 && remainingCharges.value > 0 && currentCooldown <= 0;
        return Task.FromResult(requirementsMet);
    }
    public async Task<bool> TryInteract(PlayerBody interactor)
    {
        bool canInteract = await CanInteract(interactor);
        if (!canInteract) return false;

        currentCooldown = cooldownSeconds;
        Texture2D snapshot = await ReadSnapshotAsync();
        if (snapshot == null) return false;
        
        byte[] compressed = snapshot.EncodeToJPG(textureQuality);
        Destroy(snapshot);
        OnPictureTaken?.Invoke(); // Invoke seperate to make visuals responsive
        return await RegisterPicture_ServerRpc(interactor, compressed);
    }
    #endregion

    #region Syncing
    [ServerRpc] private Task<bool> RegisterPicture_ServerRpc(PlayerBody interactor, byte[] snapshot)
    {
        Dictionary<string, object> metadata = new()
        { 
            [PICTURE_META_KEY] = snapshot 
        };

        bool success = interactor.Inventory.TryAddExact(pictureItemData, 1, metadata);

        if (success)
        {
            remainingCharges.value--;
            InvokeOnPictureTaken();
        }
        return Task.FromResult(success);
    }
    [ObserversRpc] private void InvokeOnPictureTaken()
    {
        if (isOwner) return; // Anyone but the owner, owner invokes locally
        OnPictureTaken.Invoke();
    }
    #endregion

    #region Helpers
    private void HandleChargesChangedVisuals(int value)
    {
        chargeDisplay.text = value.ToString();

        bool enoughCharges = value > 0;
        previewDisplay.enabled = enoughCharges;
        // Why: no camera toggle here. UpdatePreview decides every frame whether the camera renders.
        chargeDisplay.enabled = enoughCharges;
    }
    // Why: only the owner renders the preview, previewFps times per second. The camera is
    // enabled for single frames; the RenderTexture keeps the last image in between.
    private void UpdatePreview()
    {
        previewCamera.enabled = false;
        if (!isOwner || remainingCharges.value <= 0 || Time.unscaledTime < nextPreviewRenderTime) return;

        if (_renderTexture == null)
        {
            // Why: 24-bit depth. The old value 8 is not a documented depth size (0, 16, 24, 32),
            // and a camera that draws the scene needs a depth buffer.
            _renderTexture = new RenderTexture(textureSize.x, textureSize.y, 24);
            previewCamera.targetTexture = _renderTexture;
            previewDisplay.texture = _renderTexture;
        }

        previewCamera.enabled = true;
        nextPreviewRenderTime = Time.unscaledTime + 1f / previewFps;
    }
    private async Task<Texture2D> ReadSnapshotAsync()
    {
        // Why: the texture is created on the first preview frame; before that there is no image.
        if (_renderTexture == null) return null;

        var tcs = new TaskCompletionSource<Texture2D>();

        AsyncGPUReadback.Request(_renderTexture, 0, TextureFormat.RGB24, request =>
        {
            if (request.hasError)
            {
                tcs.SetResult(null);
                return;
            }

            Texture2D snapshot = new Texture2D(textureSize.x, textureSize.y, TextureFormat.RGB24, false);
            snapshot.SetPixelData(request.GetData<byte>(), 0);
            snapshot.Apply(false, false);
            tcs.SetResult(snapshot);
        });

        return await tcs.Task;
    }
    public void DoFlash()
    {
        if (!flash) return;

        flash.enabled = true;
        Invoke(nameof(CloseFlash), flashLifetime);
    }
    private void CloseFlash() => flash.enabled = false;
    #endregion
}