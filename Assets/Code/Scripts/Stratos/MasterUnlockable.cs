using UnityEngine;
using System.Collections.Generic;
using PurrNet;
using UnityEngine.Events;
using System.Threading.Tasks;


public class MasterUnlockable : NetworkBehaviour, IInteractable<MonoBehaviour>
{
    [SerializeField] private List<UnlockableInteractable> requiredUnlockables = new List<UnlockableInteractable>();

    public UnityEvent<bool> OnInteractionAttempt;

    public Task<bool> CanInteract(MonoBehaviour interactor)
    {
        return Task.FromResult(true);
    }

    // Why: TryInteract implements IInteractable, so its signature cannot change.
    // It now only forwards to the RPC below, which can take the extra RPCInfo parameter.
    public Task<bool> TryInteract(MonoBehaviour interactor) => TryInteract_ServerRpc(interactor);

    // Why: requireOwnership: false, because nobody owns this object and every player must be
    // able to try it. "as NetworkIdentity" gives null for anything that is not networked,
    // and then only the host passes.
    [ServerRpc(requireOwnership: false)]                      //ensures that the server handles the logic check
    private Task<bool> TryInteract_ServerRpc(MonoBehaviour interactor, RPCInfo info = default)
    {
        if (!info.IsSenderOf(interactor as NetworkIdentity)) return Task.FromResult(false);

        bool isFullyUnlocked = CheckIfAllUnlocked();         //checks if player has all requirments

        TriggerEvent_Observers(isFullyUnlocked);

        return Task.FromResult(isFullyUnlocked);
    }

    //method that loops through the checklist and verify if every lock is open
    private bool CheckIfAllUnlocked()      
    {
        if (!isServer) return false;

        if (requiredUnlockables.Count == 0) return true;

        foreach (UnlockableInteractable item in requiredUnlockables)
        {
            //This requires the 'public bool IsUnlocked' addition to UnlockableInteractable script
            if (!item.IsUnlocked)
            {
                return false;
            }
        }
        return true;
    }


    [ObserversRpc]                                              //the information goes to all players in the game
    private void TriggerEvent_Observers(bool success)
    {
        OnInteractionAttempt?.Invoke(success);

        if (success) Debug.Log("[MasterUnlockable]: Interaction Successful. All requirements met.");
        else Debug.Log("[MasterUnlockable]: Interaction Failed. Missing requirements.");
    }
}
