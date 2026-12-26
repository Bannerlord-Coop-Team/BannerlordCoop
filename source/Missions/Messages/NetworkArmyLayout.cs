using Coop.Api.Messaging;
using ProtoBuf;
using System;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Messages;

/// <summary>The leader's exact troop distribution, placement and reserve split for one layout revision.</summary>
[ProtoContract(SkipConstructor = true)]
public class NetworkArmyLayout : IEvent
{
    [ProtoMember(1)] public readonly string InstanceId;
    [ProtoMember(2)] public readonly string LeaderId;
    [ProtoMember(3)] public readonly int Revision;
    [ProtoMember(4)] public readonly ArmyFormation[] Formations;

    [ProtoMember(5)] public readonly bool Ready;

    [ProtoMember(6)] public readonly ArmyReserveSlots[] Reserves;

    public NetworkArmyLayout(string instanceId, string leaderId, int revision, ArmyFormation[] formations,
        bool ready = false, ArmyReserveSlots[] reserves = null)
    {
        InstanceId = instanceId;
        LeaderId = leaderId;
        Revision = revision;
        Formations = formations;
        Ready = ready;
        Reserves = reserves;
    }

    public bool MatchesSlot(ArmyClaim claim) =>
        Formations?.Any(f => f.Slot == claim.Slot && f.Generation == claim.Generation
            && f.Class != DeploymentFormationClass.Unset) == true;

    public bool ReplacesCaptain(ArmyClaim claim) =>
        claim.Captain && Formations?.Any(f => f.Slot == claim.Slot && f.Captain != Guid.Empty) == true;

    public NetworkArmyLayout WithoutDisplacedCaptains(ArmyClaim[] claims)
    {
        if (Formations == null || claims.Length == 0) return this;
        ArmyFormation[] copy = null;
        for (int i = 0; i < Formations.Length; i++)
        {
            var slot = Formations[i];
            if (slot.Captain == Guid.Empty || !claims.Any(c => c.Captain && c.Slot == slot.Slot)) continue;
            copy ??= (ArmyFormation[])Formations.Clone();
            copy[i] = slot.WithoutCaptain();
        }
        if (copy == null) return this;
        return new NetworkArmyLayout(InstanceId, LeaderId, Revision, copy, Ready, Reserves);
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

/// <summary>One deployment slot with its fielded agents, filters, NPC assignments and placement. Slot -1 holds unassigned agents.</summary>
[ProtoContract(SkipConstructor = true)]
public class ArmyFormation
{
    public const int UnassignedSlot = -1;
    public bool IsUnassigned => Slot == UnassignedSlot;

    [ProtoMember(1)] public readonly int Slot;
    [ProtoMember(2)] public readonly Guid[] Agents;
    [ProtoMember(3)] public readonly DeploymentFormationClass Class;
    [ProtoMember(4)] public readonly int Generation;
    [ProtoMember(5)] public readonly FormationFilterType[] Filters;
    [ProtoMember(6)] public Guid Captain { get; private set; }
    [ProtoMember(7)] public readonly Guid[] Support;
    [ProtoMember(8)] public readonly Vec2 Position;
    [ProtoMember(9)] public readonly Vec2 Direction;
    [ProtoMember(10)] public readonly float Width;
    [ProtoMember(11)] public readonly ArrangementOrder.ArrangementOrderEnum Arrangement;

    public ArmyFormation WithoutCaptain()
    {
        var copy = (ArmyFormation)MemberwiseClone();
        copy.Captain = Guid.Empty;
        return copy;
    }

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
