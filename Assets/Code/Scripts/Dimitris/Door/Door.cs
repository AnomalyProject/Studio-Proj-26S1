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

    private bool isOpen = false;// Checks if door is currently open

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

        isOpen = !isOpen;
        PlayAnimation_Observers(isOpen);
    }

    [ObserversRpc] private void PlayAnimation_Observers(bool open)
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
}
