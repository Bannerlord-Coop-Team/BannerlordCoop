using Common.Messaging;
using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;
using System;

namespace Missions.Messages;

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
