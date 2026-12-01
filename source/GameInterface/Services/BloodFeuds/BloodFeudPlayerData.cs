using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.ObjectManager;
using ProtoBuf;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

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

    // Copies, so feud state only changes through the session store
    public Dictionary<string, BloodFeudData> GetBloodFeuds(string playerClanId)
    {
        if (PlayerClanBloodFeuds == null || !PlayerClanBloodFeuds.TryGetValue(playerClanId, out var feuds)) return new();

        return feuds.ToDictionary(feud => feud.Key, feud => feud.Value.Copy());
    }

    public Dictionary<string, PendingSettlementExecution> GetPendingSettlementExecutions(Clan playerClan, IObjectManager objectManager)
    {
        if (PendingSettlementExecutions == null) return new();

        return PendingSettlementExecutions
            .Where(pending => objectManager.TryGetObject<Hero>(pending.Key, out var hero) && hero.Clan == playerClan)
            .ToDictionary(pending => pending.Key, pending => pending.Value);
    }
}
