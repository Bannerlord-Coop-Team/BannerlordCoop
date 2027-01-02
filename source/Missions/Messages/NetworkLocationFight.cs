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
    Cancelled,
    Denied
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

    [ProtoMember(7)] public readonly float HealthOnCancel;
    [ProtoMember(8)] public readonly float HealthLimitOnCancel;

    public bool IsCasualty => RemovalReason is LocationDespawnReason.Died or LocationDespawnReason.Unconscious;

    public LocationFighter(Guid agentId, bool playerSide, float health, float healthLimit, bool isNpc = false,
        LocationDespawnReason removalReason = LocationDespawnReason.Removed,
        float healthOnCancel = 0, float healthLimitOnCancel = 0)
    {
        AgentId = agentId;
        PlayerSide = playerSide;
        Health = health;
        HealthLimit = healthLimit;
        IsNpc = isNpc;
        RemovalReason = removalReason;
        HealthOnCancel = healthOnCancel;
        HealthLimitOnCancel = healthLimitOnCancel;
    }
}

/// <summary>The starter proposes a fight and reports changes. The server echoes accepted snapshots to mission members.</summary>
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

    public NetworkLocationFight WithState(LocationFightState state)
        => new NetworkLocationFight(InstanceId, FightId, StarterId, Fighters, state);
}
