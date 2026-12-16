using System.Threading.Tasks;
using PurrNet;
using UnityEngine;
using UnityEngine.Events;
/// <summary>
/// Door class that implements an interaction interface , basically open and close door
/// </summary>
[RequireComponent(typeof(Collider))]
public class Door : NetworkBehaviour, IInteractable<MonoBehaviour>
{
    [SerializeField] private Animation anim;
    [SerializeField] private string doorAnimationName = "Door Open";
    [SerializeField] UnityEvent OnStartOpen, OnStartClose;

    // Why: a plain bool lived only on the server, so late joiners and reconnecting players
    // saw open doors as closed. The server writes this and PurrNet sends it to every peer.
    private SyncVar<bool> isOpen = new SyncVar<bool>(initialValue: false, ownerAuth: false);

    public Task<bool> CanInteract(MonoBehaviour Interactor)
    {
        return Task.FromResult(!anim.isPlaying);  // Interaction is only allowed if not animating
    }
    // Attempts to interact with the door
    // Why: TryInteract implements IInteractable, so its signature cannot change.
    // It now only forwards to the RPC below, which can take the extra RPCInfo parameter.
    public Task<bool> TryInteract(MonoBehaviour Interactor) => TryInteract_ServerRpc(Interactor);

    // Why: requireOwnership: false, because nobody owns a door and every player must be able
    // to open it. The interactor can be a PlayerBody or a server object. "as NetworkIdentity"
    // gives null for anything that is not networked, and then only the host passes.
    [ServerRpc(requireOwnership: false)]
    private Task<bool> TryInteract_ServerRpc(MonoBehaviour Interactor, RPCInfo info = default)
    {
        if (!info.IsSenderOf(Interactor as NetworkIdentity)) return Task.FromResult(false);

        ToggleDoor_Server();
        return Task.FromResult(true);     
    }

    public void ToggleDoor_Server()
    {
        if (!isServer || anim.isPlaying) return;

        // Why: only the value changes here. onChanged plays the animation on every peer,
        // so the door pose and the value can no longer disagree.
        isOpen.value = !isOpen.value;
    }

    // Why: for the keypad. A toggle closed a door that was already open, and a grant that
    // came during an animation was lost. This only opens; an open door stays as it is.
    public void Open_Server()
    {
        if (!isServer || isOpen.value) return;

        isOpen.value = true;
    }

    protected override void OnSpawned()
    {
        base.OnSpawned();

        // Why: PurrNet sends the server's value to a late joiner before its spawn completes,
        // so an open door is snapped open here, without animation or sound. A value that
        // arrives later still opens the door through onChanged.
        if (isOpen.value) SnapToOpenPose();

        isOpen.onChanged += PlayAnimation;
    }

    // Why: the door can despawn with its map; leave no handler on the old SyncVar.
    protected override void OnDespawned()
    {
        base.OnDespawned();
        isOpen.onChanged -= PlayAnimation;
    }

    // Why: was the ObserversRpc PlayAnimation_Observers. It now runs from onChanged on the
    // server and on every client, so it always follows the synced value.
    private void PlayAnimation(bool open)
    {
        AnimationState state = anim[doorAnimationName];
        if (open)
        {
            state.speed = 1f;
            state.time = 0f;
            OnStartOpen?.Invoke();
        }
        else
        {
            state.speed = -1f;
            state.time = state.length;
            OnStartClose?.Invoke();
        }
        anim.Play(doorAnimationName);
    }

    // Why: puts the door at the last frame of the open clip without playing it.
    // Sample() applies the pose once; the disabled state then leaves it in place.
    private void SnapToOpenPose()
    {
        AnimationState state = anim[doorAnimationName];
        state.enabled = true;
        state.weight = 1f;
        state.normalizedTime = 1f;
        anim.Sample();
        state.enabled = false;
    }
}
