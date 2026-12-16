using PurrNet;
using Steamworks;
using UnityEngine;

public class RadialCallbacks : MonoBehaviour
{
    public void SendTextMessage(string msg)
    {
        // Why: the server takes the sender from RPCInfo, so no local SteamID is needed.
        TextChatManager.Instance.SendChatMessage(msg);
    }

    [ObserversRpc] public static void PlaySoundFromPlayer_Observers(AudioClip clip) => PlayerBody.localPlayerBody.AudioSource.PlayOneShot(clip);
}
