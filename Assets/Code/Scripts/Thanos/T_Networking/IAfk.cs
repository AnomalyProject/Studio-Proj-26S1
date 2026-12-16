using System;

public interface IAfk
{
    event Action OnAfkDetected;

    event Action OnAfkCancelled;
    bool IsAfk { get; }

    // Seconds the AFK prompt counts down before the player is removed from the lobby.
    float WarningSeconds { get; }

    // Called when the AFK prompt's countdown ends. Returns true if the player is leaving the lobby.
    bool ConfirmAfkTimeout();
}