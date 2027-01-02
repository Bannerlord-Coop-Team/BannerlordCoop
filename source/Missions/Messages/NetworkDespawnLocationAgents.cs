using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

public enum LocationDespawnReason : byte
{
    /// <summary>The NPC left the scene (passage exit / native removal) — peers fade it out.</summary>
    Removed = 0,

    /// <summary>The owner reported AgentState.Killed.</summary>
    Died = 1,

    /// <summary>The owner reported AgentState.Unconscious.</summary>
    Unconscious = 2,
}

/// <summary>Removals that need a fallen agent on the other clients.</summary>
public static class LocationDespawnReasonExtensions
{
    public static bool IsCasualty(this LocationDespawnReason reason)
        => reason is LocationDespawnReason.Died or LocationDespawnReason.Unconscious;
}

/// <summary>
/// Location NPC host to peers over the mission mesh: agents the host's native systems removed
/// (passage exits, trickle churn) or that died host-side (SR-026/SR-041). Parallel arrays; sent on
/// the same reliable-ordered stream as the spawn batches so a spawn/despawn pair for one agent
/// applies in order. A passage exit also carries the DESTINATION location id so receivers replicate
/// the roster move vanilla ChangeLocation performed on the host — otherwise a later promoted host
/// holds stale passage rosters and the NPC can never be selected to wander back.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkDespawnLocationAgents : IEvent
{
    [ProtoMember(1)]
    public readonly Guid[] AgentIds = Array.Empty<Guid>();
    [ProtoMember(2)]
    public readonly byte[] Reasons = Array.Empty<byte>();
    /// <summary>Per agent: the ObjectManager id of the location its roster entry moved to, or an empty
    /// string when the removal was not a passage move (death, plain removal).</summary>
    [ProtoMember(3)]
    public readonly string[] DestinationLocationIds = Array.Empty<string>();

    public NetworkDespawnLocationAgents(Guid[] agentIds, byte[] reasons, string[] destinationLocationIds)
    {
        AgentIds = agentIds ?? Array.Empty<Guid>();
        Reasons = reasons ?? Array.Empty<byte>();
        DestinationLocationIds = destinationLocationIds ?? Array.Empty<string>();
    }
}
