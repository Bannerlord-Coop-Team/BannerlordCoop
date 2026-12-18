using GameInterface.Services.MapEvents.TroopSupply;
using ProtoBuf;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents;

/// <summary>The participating players and map-event parties of one player-led army at mission entry.</summary>
[ProtoContract(SkipConstructor = true)]
public class BattleArmy
{
    [ProtoMember(1)] public readonly string LeaderId;
    [ProtoMember(2)] public readonly string[] Controllers;
    [ProtoMember(3)] public readonly string[] MapEventPartyIds;

    public bool Contains(Agent agent) =>
        agent?.Origin is CoopAgentOrigin origin && MapEventPartyIds.Contains(origin.MapEventPartyId);

    public BattleArmy(string leaderId, string[] controllers, string[] mapEventPartyIds)
    {
        LeaderId = leaderId;
        Controllers = controllers;
        MapEventPartyIds = mapEventPartyIds;
    }
}
