using System;

[Serializable]
public struct ClientKickVoteData
{
    public bool HasActiveVote;
    public ulong TargetSteamID;
    // Why: sent to every client; a plain string loses non-Latin names (see ClientPlayerInfo).
    public PurrNet.StringUTF8 TargetDisplayName;
    public SessionKickReason Reason;
    public int YesVotes;
    public int NoVotes;
    public int RequiredYesVotes;
    public float RemainingSeconds;
}