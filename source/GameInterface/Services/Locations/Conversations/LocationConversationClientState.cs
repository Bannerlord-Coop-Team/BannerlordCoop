using System;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Conversations;

internal readonly struct LocationConversationPending
{
    public Agent Agent { get; }
    public string LocationId { get; }
    public string CharacterId { get; }
    public int Generation { get; }
    public Func<bool> StillWanted { get; }
    public bool IsScripted => StillWanted != null;

    public LocationConversationPending(Agent agent, string locationId, string characterId, int generation,
        Func<bool> stillWanted)
    {
        Agent = agent;
        LocationId = locationId;
        CharacterId = characterId;
        Generation = generation;
        StillWanted = stillWanted;
    }
}

internal interface ILocationConversationClientState
{
    bool HasPendingOrHeld { get; }
    bool HasScripted { get; }
    string HeldNpcKey { get; }

    bool TryBeginPending(Agent agent, string locationId, string characterId, out int generation);
    bool TryTakePending(int generation, out LocationConversationPending pending);
    void QueueScripted(Agent agent, string locationId, string characterId, Func<bool> stillWanted);
    bool TryBeginScripted(float now, out LocationConversationPending request);
    void Hold(string npcKey);
    void ClearHeld();
    bool Clear();
}

/// <summary>
/// Per-client pending and held location-conversation state used by the static Harmony entry points.
/// </summary>
internal class LocationConversationClientState : ILocationConversationClientState
{
    private LocationConversationPending? pending;
    private LocationConversationPending? scripted;
    private float nextAttempt;
    private string heldNpcKey;
    private int requestGeneration;

    public bool HasPendingOrHeld => pending.HasValue || heldNpcKey != null;
    public bool HasScripted => scripted.HasValue;
    public string HeldNpcKey => heldNpcKey;

    public bool TryBeginPending(Agent agent, string locationId, string characterId, out int generation)
        => TryBeginPending(agent, locationId, characterId, null, out generation);

    private bool TryBeginPending(Agent agent, string locationId, string characterId, Func<bool> stillWanted, out int generation)
    {
        generation = 0;
        if (agent == null || locationId == null || characterId == null || HasPendingOrHeld) return false;

        generation = ++requestGeneration;
        pending = new LocationConversationPending(agent, locationId, characterId, generation, stillWanted);
        return true;
    }

    public bool TryTakePending(int generation, out LocationConversationPending value)
    {
        value = default;
        if (!pending.HasValue || pending.Value.Generation != generation) return false;

        value = pending.Value;
        pending = null;
        return true;
    }

    public void QueueScripted(Agent agent, string locationId, string characterId, Func<bool> stillWanted)
    {
        if (scripted?.Agent == agent || HeldNpcKey == LocationConversationTracker.ComposeKey(locationId, characterId)) return;
        scripted = new LocationConversationPending(agent, locationId, characterId, 0, stillWanted);
        nextAttempt = 0;
    }

    public bool TryBeginScripted(float now, out LocationConversationPending request)
    {
        request = default;
        if (!scripted.HasValue || HasPendingOrHeld || now < nextAttempt) return false;
        var target = scripted.Value;
        if (!target.StillWanted())
        {
            scripted = null;
            return false;
        }

        // A denial frees the ordinary pending slot. Retry the one-shot approach at most once per second.
        if (!TryBeginPending(target.Agent, target.LocationId, target.CharacterId, target.StillWanted, out _)) return false;
        nextAttempt = now + 1f;
        request = pending.Value;
        return true;
    }

    public void Hold(string npcKey)
    {
        heldNpcKey = npcKey;
        // A manual interaction with this same character also satisfies the queued conversation.
        if (scripted is { } target && LocationConversationTracker.ComposeKey(target.LocationId, target.CharacterId) == npcKey)
            scripted = null;
    }

    public void ClearHeld()
    {
        heldNpcKey = null;
    }

    public bool Clear()
    {
        bool hadState = HasPendingOrHeld;
        scripted = null;
        pending = null;
        heldNpcKey = null;
        return hadState;
    }
}
