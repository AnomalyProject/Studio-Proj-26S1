using UnityEngine;
using PurrNet;
using TMPro;
using UnityEngine.UI;

public class LobbyLevelSelectionTV : NetworkBehaviour
{
    [SerializeField] private LevelCatalog levelCatalog;

    [Header("Screen")]
    [SerializeField] private Image previewImage;
    [SerializeField] private TMP_Text levelNameText;
    [SerializeField] private TMP_Text progressText;
    [SerializeField] private TMP_Text selectedText;
    
    [Header("Host Controls")]
    [SerializeField] private GameObject[] hostOnlyControls;
    
     private SyncVar<int> focusedIndex = new(0, ownerAuth: false);
    
     protected override void OnSpawned(bool asServer)
     {
         base.OnSpawned(asServer);

         focusedIndex.onChanged += HandleFocusedIndexChanged;

         // Why: the session keeps the chosen level across a match, but the TV is rebuilt with the
         // lobby scene and started at 0 ("Random"). After a match it showed Random while the next
         // match used the old choice, so start from the level that is really selected.
         if (asServer) FocusSelectedLevel();

         RefreshScreen();
         RefreshHostControls();
     }

     private void FocusSelectedLevel()
     {
         if (!HasLevels() || SessionManager.Instance == null) return;

         SessionData session = SessionManager.Instance.CurrentSession;
         if (session == null || string.IsNullOrEmpty(session.SelectedLevelId)) return;

         for (int i = 0; i < levelCatalog.LevelCount; i++)
         {
             LevelDefinition level = levelCatalog.Levels[i];
             if (level == null || level.Id != session.SelectedLevelId) continue;

             if (focusedIndex.value != i) focusedIndex.value = i;
             return;
         }
     }

     protected override void OnDespawned()
     {
         focusedIndex.onChanged -=HandleFocusedIndexChanged;
         base.OnDespawned();
     }
     
     private void OnEnable()
     {
         SessionEvents.OnSessionDataChanged += RefreshScreen;
         SessionEvents.OnSessionDataChanged += RefreshHostControls;
     }

     private void OnDisable()
     {
         SessionEvents.OnSessionDataChanged -= RefreshScreen;
         SessionEvents.OnSessionDataChanged -= RefreshHostControls;
     }
     
     [ServerRpc(requireOwnership: false)]
     public void RequestNextLevel(RPCInfo info = default)
     {
         if (!WasRequestedByHost(info)) return;
         if (!HasLevels()) return;

         int newIndex = focusedIndex.value + 1;

         if (newIndex >= levelCatalog.LevelCount) newIndex = 0;

         focusedIndex.value = newIndex;
         SelectFocusedLevel(info.sender);
     }
     
     [ServerRpc(requireOwnership: false)]
     public void RequestPreviousLevel(RPCInfo info = default)
     {
         if (!WasRequestedByHost(info)) return;
         if (!HasLevels()) return;

         int newIndex = focusedIndex.value - 1;

         if (newIndex < 0) newIndex = levelCatalog.LevelCount - 1;

         focusedIndex.value = newIndex;
         SelectFocusedLevel(info.sender);
     }
     
     private void RefreshScreen()
     {
        if (!HasLevels()) return;
        if (!levelCatalog.TryGetLevel(focusedIndex.value, out LevelDefinition level)) return;

        if (levelNameText != null) levelNameText.text = level.DisplayName;
        if (progressText != null) progressText.text = $"{focusedIndex.value + 1}/{levelCatalog.LevelCount}";

        if (previewImage != null)
        {
            previewImage.sprite = level.Preview;
            previewImage.enabled = level.Preview != null;
        }

        if (selectedText != null)
        {
            selectedText.text = IsCurrentlySelected(level) ? "Selected" : "Select";
        }
    }
     
     private void RefreshHostControls()
     {
         bool canControl = CanLocalPlayerControl();

         for (int i = 0; i < hostOnlyControls.Length; i++)
         {
             if (hostOnlyControls[i] != null) hostOnlyControls[i].SetActive(canControl);
         }
     }
     
     public bool CanLocalPlayerControl()
     {
         return SessionManager.Instance != null && SessionManager.Instance.IsHost;
     }
     
     //helpers
     private void HandleFocusedIndexChanged(int _)
     {
         RefreshScreen();
     }

     private bool WasRequestedByHost(RPCInfo info)
     {
         return SessionManager.Instance != null && SessionManager.Instance.IsPlayerHost(info.sender);
     }
     
     private bool IsCurrentlySelected(LevelDefinition level)
     {
         if (SessionManager.Instance == null || level == null) return false;
         
         if (SessionManager.Instance.CurrentSession != null)
         {
             return SessionManager.Instance.CurrentSession.SelectedLevelId == level.Id;
         }

         return SessionManager.Instance.LatestClientSession.SelectedLevelId == level.Id;
     }

     private bool HasLevels()
     {
         return levelCatalog != null && levelCatalog.Levels != null && levelCatalog.Levels.Count > 0;
     }
     
     private void SelectFocusedLevel(PlayerID sender)
     {
         if (SessionManager.Instance == null) return;
         if (!levelCatalog.TryGetLevel(focusedIndex.value, out LevelDefinition level)) return;

         SessionManager.Instance.SelectLevelFromServer(level.Id, sender);
     }
}
