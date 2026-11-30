namespace GameInterface.Services.Villages.Data;

/// <summary>Server outcome of a village force-action Continue request.</summary>
public enum ForceActionConclusionDecision
{
    /// <summary>The battle is unavailable or the requester is outside its attacker side. No reply is sent.</summary>
    Ignore,
    /// <summary>Defenders remain or a battle mode has started. The client returns to the encounter.</summary>
    Deny,
    /// <summary>The server can conclude the force action as an attacker victory.</summary>
    Conclude
}
