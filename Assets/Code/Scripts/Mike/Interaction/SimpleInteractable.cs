using System.Threading.Tasks;
using UnityEngine.Events;
using UnityEngine;
using PurrNet;

public class SimpleInteractable : NetworkBehaviour, IInteractable<MonoBehaviour>
{
    public UnityEvent OnInteracted;
    public Task<bool> CanInteract(MonoBehaviour interactor) => Task.FromResult(true);

    // Why: TryInteract implements IInteractable, so its signature cannot change.
    // It now only forwards to the RPC below, which can take the extra RPCInfo parameter.
    public Task<bool> TryInteract(MonoBehaviour interactor) => TryInteract_ServerRpc(interactor);

    // Why: requireOwnership: false, because nobody owns this object and every player must be
    // able to use it. "as NetworkIdentity" gives null for anything that is not networked,
    // and then only the host passes.
    [ServerRpc(requireOwnership: false)]
    private Task<bool> TryInteract_ServerRpc(MonoBehaviour interactor, RPCInfo info = default)
    {
        if (!info.IsSenderOf(interactor as NetworkIdentity)) return Task.FromResult(false);

        InvokeInteracted();
        return Task.FromResult(true);
    }

    [ObserversRpc]
    private void InvokeInteracted() => OnInteracted?.Invoke();
}
