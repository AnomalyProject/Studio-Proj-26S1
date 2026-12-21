using System.Threading.Tasks;
using UnityEngine.Events;
using UnityEngine;

public class CollectibleInteractable : MonoBehaviour, IInteractable<PlayerBody>
{
    [SerializeField, Tooltip("Used specifically for the tutorial collectible, which is mandatory to gather in order to move on.")] private bool alwaysGatherable;
    [SerializeField] private CollectibleSO collectibleData;
    [SerializeField, Tooltip("Called each time the collectible is switched on if already gathered, or after succesfully collecting via interaction.")] private UnityEvent onDisableEffects;
    [SerializeField] private UnityEvent onCollected;

    public CollectibleSO CollectibleData => collectibleData;
    public bool CollectibleGathered => RefrenceManager.CurrentSave.collectiblesGathered.Contains(collectibleData.ID);

    private AudioSource chime;

    private void Awake() => chime = GetComponent<AudioSource>();

    // Why: Start runs only once, but switching a parent off and on replays the chime's Play On Awake.
    // The Tavern's Duck Rogers sits under the map's base "Level", which every floor change toggles,
    // so players heard a duck they had already collected. Check the save each time the collectible is
    // switched on. Play On Awake is turned off first, so this works whichever of the two components
    // wakes first (on the duck prefabs this script comes before the AudioSource).
    private void OnEnable()
    {
        if (!CollectibleGathered || alwaysGatherable) return;
        if (chime != null) chime.playOnAwake = false;
        onDisableEffects.Invoke();
    }

    public Task<bool> CanInteract(PlayerBody interactor) => Task.FromResult(!CollectibleGathered || alwaysGatherable);
    public async Task<bool> TryInteract(PlayerBody interactor)
    {
        RefrenceManager.CurrentSave.collectiblesGathered.Add(collectibleData.ID);
        AchievementTracker.CollectibleGathered(collectibleData);
        onDisableEffects.Invoke();
        onCollected.Invoke();
        await Task.Run(() => SaveSystem.QuickSave(RefrenceManager.CurrentSave));
        return true;
    }
}