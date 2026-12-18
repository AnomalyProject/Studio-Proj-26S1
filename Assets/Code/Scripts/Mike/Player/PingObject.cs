using PurrNet;
using UnityEngine;
using UnityEngine.UI;

public class PingObject : NetworkBehaviour
{
    [SerializeField] private float scaleMultiplier = 0.5f;
    [SerializeField] private Image pingImage;

    private void LateUpdate()
    {
        if (PlayerBody.localPlayerBody == null) return;
        Transform target = PlayerBody.localPlayerBody.CameraController.transform;
        transform.LookAt(target.position, target.up);

        float distance = Vector3.Distance(target.position, transform.position);
        float scale = distance * scaleMultiplier;

        transform.localScale = Vector3.one * scale;
    }

    // Why: sent right after the server spawns the ping; buffered so a client that sets up the ping
    // after the call still gets the player's colour instead of the default.
    [ObserversRpc(bufferLast: true)] public void SetColor_Observers(Color color) => pingImage.color = color;
}