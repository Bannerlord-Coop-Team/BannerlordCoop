using GameInterface.Services.BloodFeuds.Data;
using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.BloodFeuds;

/// <summary>
/// ExecutionCampaignBehavior and the Clan blood feud fields track blood feuds for only one player clan,
/// so every player clan gets its own copy and players in the same clan share it
/// </summary>
[ProtoContract(SkipConstructor = true)]
public class BloodFeudPlayerData
{
    // Dictionary<PlayerClanId, Dictionary<ClanId, BloodFeudData>> for Clan._hasBloodFeudWithPlayer and its execution counts
    [ProtoMember(1)]
    public Dictionary<string, Dictionary<string, BloodFeudData>> PlayerClanBloodFeuds { get; }

    // Dictionary<ClanMemberHeroId, PendingSettlementExecution> for _pendingClanMemberSettlementExecutions, the player clan is the hero's current clan
    [ProtoMember(2)]
    public Dictionary<string, PendingSettlementExecution> PendingSettlementExecutions { get; }

    // PrisonerHeroIds for _heroesPendingMapEventEndToBeExecuted, the player clan is the captor's current clan
    [ProtoMember(3)]
    public List<string> HeroesPendingMapEventEndExecution { get; }

    public BloodFeudPlayerData(
        Dictionary<string, Dictionary<string, BloodFeudData>> playerClanBloodFeuds,
        Dictionary<string, PendingSettlementExecution> pendingSettlementExecutions,
        List<string> heroesPendingMapEventEndExecution)
    {
        PlayerClanBloodFeuds = playerClanBloodFeuds ?? new();
        PendingSettlementExecutions = pendingSettlementExecutions ?? new();
        HeroesPendingMapEventEndExecution = heroesPendingMapEventEndExecution ?? new();
    }
}
