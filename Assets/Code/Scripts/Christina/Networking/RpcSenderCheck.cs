using PurrNet;

// Why: with the new rules, a ServerRpc on a world object (door, vendor, switch) needs
// requireOwnership: false, because players do not own those objects. The RPC then accepts
// calls from any client, so the server must check that the player named in the call is
// the player who sent it. Otherwise a modified client could act as someone else.
public static class RpcSenderCheck
{
    public static bool IsSenderOf(this RPCInfo info, NetworkIdentity claimed)
    {
        // Why: on a listen server, server code (AI, triggers, GameManager) that calls a
        // ServerRpc goes through the host's own client, so the sender is the host.
        // The host may act for any object.
        if (info.IsFromHost()) return true;

        // Why: a client may only act through an object it owns, e.g. its own PlayerBody.
        return claimed != null && claimed.owner == info.sender;
    }

    // Why: for RPCs that only the host may run (game flow, elevators).
    public static bool IsFromHost(this RPCInfo info) =>
        info.manager != null && info.sender == info.manager.localPlayer;
}
