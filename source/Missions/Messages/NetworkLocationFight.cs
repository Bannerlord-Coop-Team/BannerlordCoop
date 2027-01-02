using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace Missions.Messages;

/// <summary>Only the starter runs the end callback. A cancellation never awards a win.</summary>
public enum LocationFightState
{
    Start,
    Progress,
    Won,
    Lost,
    Cancelled
}

/// <summary>Mission ids distinguish even two thugs of the same character type.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct LocationFighter
{
    [ProtoMember(1)] public readonly Guid AgentId;
    [ProtoMember(2)] public readonly bool PlayerSide;
    [ProtoMember(3)] public readonly float Health;
    [ProtoMember(4)] public readonly float HealthLimit;

    [ProtoMember(5)] public readonly bool IsNpc;

    [ProtoMember(6)] public readonly LocationDespawnReason RemovalReason;

    public bool IsCasualty => RemovalReason is LocationDespawnReason.Died or LocationDespawnReason.Unconscious;

    public LocationFighter(Guid agentId, bool playerSide, float health, float healthLimit, bool isNpc = false,
        LocationDespawnReason removalReason = LocationDespawnReason.Removed)
    {
        AgentId = agentId;
        PlayerSide = playerSide;
        Health = health;
        HealthLimit = healthLimit;
        IsNpc = isNpc;
        RemovalReason = removalReason;
    }
}

/// <summary>The server identifies the proposed starter from the sending peer.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkRequestLocationFight : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly Guid FightId;
    [ProtoMember(3)] public readonly LocationFighter[] Fighters;

    public NetworkRequestLocationFight(string instanceId, Guid fightId, LocationFighter[] fighters)
    {
        InstanceId = instanceId;
        FightId = fightId;
        Fighters = fighters;
    }
}

/// <summary>Only the requesting player needs to release the pending start.</summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkLocationFightRefused : IEvent
{
    [ProtoMember(1)] public readonly Guid FightId;

    public NetworkLocationFightRefused(Guid fightId) => FightId = fightId;
}

/// <summary>Snapshot of a granted fight, including the starter's progress and final result.</summary>
[ProtoContract(SkipConstructor = true)]
public sealed class NetworkLocationFight : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly Guid FightId;
    [ProtoMember(3)] public readonly string StarterId;
    [ProtoMember(4)] public readonly LocationFighter[] Fighters;
    [ProtoMember(5)] public readonly LocationFightState State;

    public NetworkLocationFight(string instanceId, Guid fightId, string starterId,
        LocationFighter[] fighters, LocationFightState state)
    {
        InstanceId = instanceId;
        FightId = fightId;
        StarterId = starterId;
        Fighters = fighters;
        State = state;
    }

    public bool IsOver => State != LocationFightState.Start && State != LocationFightState.Progress;

    public NetworkLocationFight WithState(LocationFightState state)
        => new NetworkLocationFight(InstanceId, FightId, StarterId, Fighters, state);
}
