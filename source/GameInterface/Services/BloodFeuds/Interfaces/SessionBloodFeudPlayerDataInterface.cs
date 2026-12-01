using GameInterface.CoopSessionData;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Owns <see cref="BloodFeudPlayerData"/>, the blood feuds kept per player clan and the pending executions kept per hero, and answers who counts as a player clan.
/// Feuds go out as copies, so they only change through <see cref="SetBloodFeud"/> and <see cref="CountExecution"/>.
/// </summary>
public interface ISessionBloodFeudPlayerDataInterface : IGameAbstraction
{
    List<BloodFeudPlayerClan> GroupPlayersByCurrentClan();
    bool TryGetPlayerClan(Clan clan, out BloodFeudPlayerClan playerClan);
    bool CanBeExecutedAutomatically(PartyBase captorParty, Hero prisoner);
    bool HasBloodFeud(Clan playerClan, Clan clan);
    bool HasBloodFeud(string playerClanId, Clan clan);
    bool HasBloodFeudWithAnyPlayer(Clan clan);
    bool TryGetBloodFeud(string playerClanId, Clan clan, out BloodFeudData feud);
    Dictionary<string, BloodFeudData> GetBloodFeuds(string playerClanId);
    void SetBloodFeud(string playerClanId, string clanId, bool hasBloodFeud, bool clearExecutionCounts);
    bool CountExecution(string playerClanId, Clan clan, bool executedByPlayerClan);
    Dictionary<string, PendingSettlementExecution> GetPendingSettlementExecutions(Clan playerClan);
    bool TryGetPendingSettlementExecution(string heroId, out PendingSettlementExecution pendingExecution);
    void AddPendingSettlementExecution(string heroId, PendingSettlementExecution pendingExecution);
    void RemovePendingSettlementExecution(string heroId);
    IReadOnlyList<string> GetPendingMapEventEndExecutions();
    void AddPendingMapEventEndExecution(string heroId);
    void RemovePendingMapEventEndExecution(string heroId);
    void RemovePendingExecutions(string heroId);
}

internal class SessionBloodFeudPlayerDataInterface : ISessionBloodFeudPlayerDataInterface
{
    private readonly ICoopSessionProvider coopSessionProvider;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;

    private BloodFeudPlayerData Data => coopSessionProvider.CoopSession.BloodFeudPlayerData;

    public SessionBloodFeudPlayerDataInterface(ICoopSessionProvider coopSessionProvider, IObjectManager objectManager, IPlayerManager playerManager)
    {
        this.coopSessionProvider = coopSessionProvider;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
    }

    public List<BloodFeudPlayerClan> GroupPlayersByCurrentClan()
    {
        var playerClans = new List<BloodFeudPlayerClan>();
        foreach (var player in playerManager.Players)
        {
            if (!objectManager.TryGetObject<Hero>(player.HeroId, out var hero) || hero.Clan == null) continue;

            var playerClan = playerClans.FirstOrDefault(candidate => candidate.Clan == hero.Clan);
            if (playerClan == null)
            {
                if (!objectManager.TryGetId(hero.Clan, out var clanId)) continue;

                playerClan = new BloodFeudPlayerClan(hero.Clan, clanId);
                playerClans.Add(playerClan);
            }
            playerClan.Players.Add(player);
        }
        return playerClans;
    }

    public bool TryGetPlayerClan(Clan clan, out BloodFeudPlayerClan playerClan)
    {
        playerClan = clan == null ? null : GroupPlayersByCurrentClan().FirstOrDefault(candidate => candidate.Clan == clan);
        return playerClan != null;
    }

    public bool CanBeExecutedAutomatically(PartyBase captorParty, Hero prisoner)
    {
        return HeroExecutionRules.IsExecutable(prisoner, out _) && !IsHeldByPlayers(captorParty, prisoner);
    }

    public bool HasBloodFeud(Clan playerClan, Clan clan)
    {
        return objectManager.TryGetId(playerClan, out var playerClanId) && HasBloodFeud(playerClanId, clan);
    }

    public bool HasBloodFeud(string playerClanId, Clan clan)
    {
        return TryGetStoredBloodFeud(playerClanId, clan, out var feud) && feud.HasBloodFeud;
    }

    public bool HasBloodFeudWithAnyPlayer(Clan clan)
    {
        return GroupPlayersByCurrentClan().Any(playerClan => HasBloodFeud(playerClan.ClanId, clan));
    }

    public bool TryGetBloodFeud(string playerClanId, Clan clan, out BloodFeudData feud)
    {
        if (!TryGetStoredBloodFeud(playerClanId, clan, out var storedFeud))
        {
            feud = null;
            return false;
        }

        feud = storedFeud.Copy();
        return true;
    }

    public Dictionary<string, BloodFeudData> GetBloodFeuds(string playerClanId)
    {
        return Data.GetBloodFeuds(playerClanId);
    }

    public void SetBloodFeud(string playerClanId, string clanId, bool hasBloodFeud, bool clearExecutionCounts)
    {
        BloodFeudData feud = GetOrAdd(GetOrAdd(Data.PlayerClanBloodFeuds, playerClanId), clanId);
        feud.HasBloodFeud = hasBloodFeud;
        if (clearExecutionCounts)
        {
            feud.ExecutionsDoneCount = 0;
            feud.ExecutionsReceivedCount = 0;
        }
    }

    // Counts only while the feud is on, and like vanilla's clan fields the counts are the feuded clan's executions done and received
    public bool CountExecution(string playerClanId, Clan clan, bool executedByPlayerClan)
    {
        if (!TryGetStoredBloodFeud(playerClanId, clan, out var feud) || !feud.HasBloodFeud) return false;

        if (executedByPlayerClan)
            feud.ExecutionsReceivedCount++;
        else
            feud.ExecutionsDoneCount++;
        return true;
    }

    public Dictionary<string, PendingSettlementExecution> GetPendingSettlementExecutions(Clan playerClan)
    {
        return Data.GetPendingSettlementExecutions(playerClan, objectManager);
    }

    public bool TryGetPendingSettlementExecution(string heroId, out PendingSettlementExecution pendingExecution)
    {
        return Data.PendingSettlementExecutions.TryGetValue(heroId, out pendingExecution);
    }

    public void AddPendingSettlementExecution(string heroId, PendingSettlementExecution pendingExecution)
    {
        Data.PendingSettlementExecutions[heroId] = pendingExecution;
    }

    public void RemovePendingSettlementExecution(string heroId)
    {
        Data.PendingSettlementExecutions.Remove(heroId);
    }

    public IReadOnlyList<string> GetPendingMapEventEndExecutions()
    {
        return Data.HeroesPendingMapEventEndExecution.ToArray();
    }

    public void AddPendingMapEventEndExecution(string heroId)
    {
        if (!Data.HeroesPendingMapEventEndExecution.Contains(heroId))
            Data.HeroesPendingMapEventEndExecution.Add(heroId);
    }

    public void RemovePendingMapEventEndExecution(string heroId)
    {
        Data.HeroesPendingMapEventEndExecution.Remove(heroId);
    }

    public void RemovePendingExecutions(string heroId)
    {
        RemovePendingSettlementExecution(heroId);
        RemovePendingMapEventEndExecution(heroId);
    }

    private bool TryGetStoredBloodFeud(string playerClanId, Clan clan, out BloodFeudData feud)
    {
        feud = null;
        return clan != null &&
            objectManager.TryGetId(clan, out var clanId) &&
            Data.PlayerClanBloodFeuds.TryGetValue(playerClanId, out var feuds) &&
            feuds.TryGetValue(clanId, out feud);
    }

    // Players decide on captives they hold or their clan's dungeons hold, and between two player clans nothing is executed automatically
    private bool IsHeldByPlayers(PartyBase captorParty, Hero prisoner)
    {
        if (captorParty == null) return false;
        if (captorParty.LeaderHero?.IsPlayerHero() == true) return true;
        if (TryGetPlayerClan(captorParty.Settlement?.OwnerClan, out _)) return true;

        return TryGetPlayerClan(captorParty.MobileParty?.ActualClan, out _) && TryGetPlayerClan(prisoner.Clan, out _);
    }

    private static TValue GetOrAdd<TValue>(Dictionary<string, TValue> dictionary, string key) where TValue : new()
    {
        if (!dictionary.TryGetValue(key, out var value))
        {
            value = new TValue();
            dictionary[key] = value;
        }
        return value;
    }
}
