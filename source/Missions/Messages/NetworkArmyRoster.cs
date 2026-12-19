using Coop.Api.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;
using System;

namespace Missions.Messages;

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
