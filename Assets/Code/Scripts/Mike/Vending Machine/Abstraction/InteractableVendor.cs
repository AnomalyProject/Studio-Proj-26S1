using PurrNet;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

public abstract class InteractableVendor : VendorBase, IInteractable<PlayerBody>
{
    [SerializeField, Min(0)] int usageCost = 1;
    [SerializeField] protected TextMeshPro priceText;
    public Task<bool> CanInteract(PlayerBody interactor) => 
        Task.FromResult(interactor.Inventory.EnoughQuantity(CurrencyItem, usageCost) && itemStash.UsedSlots > 0);

    protected override void OnSpawned()
    {
        base.OnSpawned();
        priceText.text = usageCost == 0? "For Free!": $"Only {usageCost} Duckies!";
    }
    // Why: TryInteract implements IInteractable, so its signature cannot change.
    // It now only forwards to the RPC below, which can take the extra RPCInfo parameter.
    public Task<bool> TryInteract(PlayerBody interactor) => TryInteract_ServerRpc(interactor);

    // Why: requireOwnership: false, because nobody owns a vending machine and every player
    // must be able to use it. IsSenderOf rejects a client that names another player's body,
    // so nobody can pay with another player's currency.
    [ServerRpc(requireOwnership: false)]
    private async Task<bool> TryInteract_ServerRpc(PlayerBody interactor, RPCInfo info = default)
    {
        if (!info.IsSenderOf(interactor)) return false;

        bool canInteract = await CanInteract(interactor);
        if (!canInteract) return false;

        interactor.Inventory.Remove(CurrencyItem, usageCost); // Remove currency to make space just in case
        bool success = TryInteractBehaviour(interactor);

        if (success) InvokeTransferSuccess();
        else interactor.Inventory.Add(CurrencyItem, usageCost); // Return currency on failure.
        return success;
    }

    [ObserversRpc] void InvokeTransferSuccess() => OnTransferSuccess?.Invoke();
    protected abstract bool TryInteractBehaviour(PlayerBody interactor);
}