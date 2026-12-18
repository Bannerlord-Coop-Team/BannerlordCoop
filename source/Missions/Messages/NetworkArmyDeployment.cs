using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Messages;

/// <summary>A campaign disconnect while loading can precede membership in the mission mesh.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyMemberAbsent : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;

    public NetworkArmyMemberAbsent(string instanceId, string controllerId)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
    }
}

/// <summary>Ends one supplier's private preview batches with the unfielded reserves.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyRoster : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly Guid[] Agents;
    [ProtoMember(4)] public readonly PartyReserve[] Reserves;

    public NetworkArmyRoster(string instanceId, string controllerId, Guid[] agents, PartyReserve[] reserves)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        Agents = agents;
        Reserves = reserves;
    }
}

/// <summary>Accounts for the full grant and adopted previews for one set of survivors.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyRecoveryRoster : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string ControllerId;
    [ProtoMember(3)] public readonly Guid[] Agents;
    [ProtoMember(4)] public readonly PartyReserve[] Reserves;
    [ProtoMember(5)] public readonly string[] Survivors;

    public NetworkArmyRecoveryRoster(string instanceId, string controllerId, Guid[] agents, PartyReserve[] reserves, string[] survivors)
    {
        InstanceId = instanceId;
        ControllerId = controllerId;
        Agents = agents;
        Reserves = reserves;
        Survivors = survivors;
    }
}

/// <summary>The leader's exact troop distribution, placement and reserve split for one layout revision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyDeployment : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string LeaderId;
    [ProtoMember(3)] public readonly int Revision;
    [ProtoMember(4)] public readonly ArmyFormation[] Formations;

    [ProtoMember(5)] public readonly bool Ready;

    [ProtoMember(6)] public readonly ArmyReserveSlots[] Reserves;

    public NetworkArmyDeployment(string instanceId, string leaderId, int revision, ArmyFormation[] formations,
        bool ready = false, ArmyReserveSlots[] reserves = null)
    {
        InstanceId = instanceId;
        LeaderId = leaderId;
        Revision = revision;
        Formations = formations;
        Ready = ready;
        Reserves = reserves;
    }
}

/// <summary>Parallel seed and slot arrays identify unfielded troops within their original party.</summary>
[ProtoContract(SkipConstructor = true)]
public class ArmyReserveSlots
{
    [ProtoMember(1)] public readonly string PartyId;
    [ProtoMember(2)] public readonly int[] Seeds;
    [ProtoMember(3)] public readonly byte[] Slots;

    public ArmyReserveSlots(string partyId, int[] seeds, byte[] slots)
    {
        PartyId = partyId;
        Seeds = seeds;
        Slots = slots;
    }
}

/// <summary>One deployment slot with its fielded agents, filters, NPC assignments and placement.</summary>
[ProtoContract(SkipConstructor = true)]
public class ArmyFormation
{
    [ProtoMember(1)] public readonly int Slot;
    [ProtoMember(2)] public readonly Guid[] Agents;
    [ProtoMember(3)] public readonly DeploymentFormationClass Class;
    [ProtoMember(4)] public readonly int Generation;
    [ProtoMember(5)] public readonly FormationFilterType[] Filters;
    [ProtoMember(6)] public Guid Captain;
    [ProtoMember(7)] public readonly Guid[] Support;
    [ProtoMember(8)] public readonly Vec2 Position;
    [ProtoMember(9)] public readonly Vec2 Direction;
    [ProtoMember(10)] public readonly float Width;
    [ProtoMember(11)] public readonly ArrangementOrder.ArrangementOrderEnum Arrangement;

    public ArmyFormation WithoutCaptain() =>
        new(Slot, Agents, Class, Generation, Filters, Guid.Empty, Support, Position, Direction, Width, Arrangement);

    public ArmyFormation(int slot, Guid[] agents, DeploymentFormationClass formationClass, int generation,
        FormationFilterType[] filters = null, Guid captain = default, Guid[] support = null,
        Vec2 position = default, Vec2 direction = default, float width = 0,
        ArrangementOrder.ArrangementOrderEnum arrangement = ArrangementOrder.ArrangementOrderEnum.Line)
    {
        Slot = slot;
        Class = formationClass;
        Generation = generation;
        Filters = filters;
        Captain = captain;
        Support = support;
        Position = position;
        Direction = direction;
        Width = width;
        Arrangement = arrangement;
        Agents = agents;
    }
}
