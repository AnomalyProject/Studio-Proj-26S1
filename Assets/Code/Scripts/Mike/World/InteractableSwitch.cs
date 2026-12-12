using PurrNet;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

public class InteractableSwitch : NetworkBehaviour, IInteractable<MonoBehaviour>
{
    protected SyncVar<bool> isOn { get; private set; } = new(false, ownerAuth: false);
    [SerializeField] protected UnityEvent OnSwitchOn, OnSwitchOff;

    protected virtual void Awake() => isOn.onChanged += InvokeOnSwitch_ObserversRpc;
    public virtual Task<bool> CanInteract(MonoBehaviour interactor) => Task.FromResult(true);
    // Why: TryInteract implements IInteractable, so its signature cannot change.
    // It now only forwards to the RPC below, which can take the extra RPCInfo parameter.
    public Task<bool> TryInteract(MonoBehaviour interactor) => TryInteract_ServerRpc(interactor);

    // Why: requireOwnership: false, because nobody owns a switch and every player must be able
    // to flip it. "as NetworkIdentity" gives null for anything that is not networked, and
    // then only the host passes.
    [ServerRpc(requireOwnership: false)]
    private Task<bool> TryInteract_ServerRpc(MonoBehaviour interactor, RPCInfo info = default)
    {
        if (!info.IsSenderOf(interactor as NetworkIdentity)) return Task.FromResult(false);

        isOn.value = !isOn.value;
        return Task.FromResult(true);
    }

    [ObserversRpc] private void InvokeOnSwitch_ObserversRpc(bool isOn)
    {
        if (isOn) OnSwitchOn?.Invoke();
        else OnSwitchOff?.Invoke();
    }

    public void SetSwitch_Server(bool toggledOn)
    {
        if(!isServer) return;
        isOn.value = toggledOn;
    }
}