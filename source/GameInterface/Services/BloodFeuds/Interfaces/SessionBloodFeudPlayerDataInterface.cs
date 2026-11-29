using GameInterface.CoopSessionData;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Owns <see cref="BloodFeudPlayerData"/>, the blood feuds and pending executions kept per player clan, and answers who counts as a player clan.
/// </summary>
public interface ISessionBloodFeudPlayerDataInterface : IGameAbstraction
{
    List<BloodFeudPlayerClan> GroupPlayersByCurrentClan();
    bool TryGetPlayerClan(Clan clan, out BloodFeudPlayerClan playerClan);
    bool IsHeldByPlayers(PartyBase captorParty, Hero prisoner);
    bool HasBloodFeud(Clan playerClan, Clan clan);
    bool HasBloodFeud(string playerClanId, Clan clan);
    bool HasBloodFeudWithAnyPlayer(Clan clan);
    bool TryGetBloodFeud(string playerClanId, Clan clan, out BloodFeudData feud);
    Dictionary<string, BloodFeudData> GetBloodFeuds(string playerClanId);
    void SetBloodFeud(string playerClanId, string clanId, bool hasBloodFeud, bool clearExecutionCounts);
    bool CountExecution(string playerClanId, Clan clan, bool executedByPlayerClan);
    Dictionary<string, PendingSettlementExecution> GetPendingSettlementExecutions(string playerClanId);
    bool TryGetPendingSettlementExecution(string playerClanId, string heroId, out PendingSettlementExecution pendingExecution);
    bool TryFindPendingSettlementExecution(string heroId, out string playerClanId, out PendingSettlementExecution pendingExecution);
    void AddPendingSettlementExecution(string playerClanId, string heroId, PendingSettlementExecution pendingExecution);
    void RemovePendingSettlementExecution(string playerClanId, string heroId);
    IReadOnlyList<string> GetPendingMapEventEndExecutions(string playerClanId);
    void AddPendingMapEventEndExecution(string playerClanId, string heroId);
    void RemovePendingMapEventEndExecution(string playerClanId, string heroId);
    bool RemovePendingMapEventEndExecutionsForHero(string heroId);
    bool IsPendingExecution(string heroId);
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

    // Players decide on captives they hold or their clan's dungeons hold, and between two player clans nothing is executed automatically
    public bool IsHeldByPlayers(PartyBase captorParty, Hero prisoner)
    {
        if (captorParty == null) return false;
        if (captorParty.LeaderHero?.IsPlayerHero() == true) return true;
        if (TryGetPlayerClan(captorParty.Settlement?.OwnerClan, out _)) return true;

        return TryGetPlayerClan(captorParty.MobileParty?.ActualClan, out _) && TryGetPlayerClan(prisoner.Clan, out _);
    }

    public bool HasBloodFeud(Clan playerClan, Clan clan)
    {
        return objectManager.TryGetId(playerClan, out var playerClanId) && HasBloodFeud(playerClanId, clan);
    }

    public bool HasBloodFeud(string playerClanId, Clan clan)
    {
        return TryGetBloodFeud(playerClanId, clan, out var feud) && feud.HasBloodFeud;
    }

    public bool HasBloodFeudWithAnyPlayer(Clan clan)
    {
        return GroupPlayersByCurrentClan().Any(playerClan => HasBloodFeud(playerClan.ClanId, clan));
    }

    public bool TryGetBloodFeud(string playerClanId, Clan clan, out BloodFeudData feud)
    {
        feud = null;
        return clan != null &&
            objectManager.TryGetId(clan, out var clanId) &&
            Data.PlayerClanBloodFeuds.TryGetValue(playerClanId, out var feuds) &&
            feuds.TryGetValue(clanId, out feud);
    }

    public Dictionary<string, BloodFeudData> GetBloodFeuds(string playerClanId)
    {
        return Data.PlayerClanBloodFeuds.TryGetValue(playerClanId, out var feuds) ? feuds : new Dictionary<string, BloodFeudData>();
    }

    public void SetBloodFeud(string playerClanId, string clanId, bool hasBloodFeud, bool clearExecutionCounts)
    {
        if (!Data.PlayerClanBloodFeuds.TryGetValue(playerClanId, out var feuds))
        {
            feuds = new Dictionary<string, BloodFeudData>();
            Data.PlayerClanBloodFeuds[playerClanId] = feuds;
        }

        if (!feuds.TryGetValue(clanId, out var feud))
        {
            feud = new BloodFeudData();
            feuds[clanId] = feud;
        }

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
        if (!TryGetBloodFeud(playerClanId, clan, out var feud) || !feud.HasBloodFeud) return false;

        if (executedByPlayerClan)
            feud.ExecutionsReceivedCount++;
        else
            feud.ExecutionsDoneCount++;
        return true;
    }

    public Dictionary<string, PendingSettlementExecution> GetPendingSettlementExecutions(string playerClanId)
    {
        return Data.PlayerClanPendingSettlementExecutions.TryGetValue(playerClanId, out var pendingExecutions)
            ? pendingExecutions
            : new Dictionary<string, PendingSettlementExecution>();
    }

    public bool TryGetPendingSettlementExecution(string playerClanId, string heroId, out PendingSettlementExecution pendingExecution)
    {
        pendingExecution = null;
        return Data.PlayerClanPendingSettlementExecutions.TryGetValue(playerClanId, out var pendingExecutions) &&
            pendingExecutions.TryGetValue(heroId, out pendingExecution);
    }

    // A hero has one clan, so at most one player clan holds a pending execution for them
    public bool TryFindPendingSettlementExecution(string heroId, out string playerClanId, out PendingSettlementExecution pendingExecution)
    {
        foreach (var pendingExecutions in Data.PlayerClanPendingSettlementExecutions)
        {
            if (!pendingExecutions.Value.TryGetValue(heroId, out pendingExecution)) continue;

            playerClanId = pendingExecutions.Key;
            return true;
        }

        playerClanId = null;
        pendingExecution = null;
        return false;
    }

    public void AddPendingSettlementExecution(string playerClanId, string heroId, PendingSettlementExecution pendingExecution)
    {
        if (!Data.PlayerClanPendingSettlementExecutions.TryGetValue(playerClanId, out var pendingExecutions))
        {
            pendingExecutions = new Dictionary<string, PendingSettlementExecution>();
            Data.PlayerClanPendingSettlementExecutions[playerClanId] = pendingExecutions;
        }
        pendingExecutions[heroId] = pendingExecution;
    }

    public void RemovePendingSettlementExecution(string playerClanId, string heroId)
    {
        if (Data.PlayerClanPendingSettlementExecutions.TryGetValue(playerClanId, out var pendingExecutions))
            pendingExecutions.Remove(heroId);
    }

    public IReadOnlyList<string> GetPendingMapEventEndExecutions(string playerClanId)
    {
        return Data.PlayerClanHeroesPendingMapEventEndExecution.TryGetValue(playerClanId, out var pendingExecutions)
            ? pendingExecutions.ToArray()
            : Array.Empty<string>();
    }

    public void AddPendingMapEventEndExecution(string playerClanId, string heroId)
    {
        if (!Data.PlayerClanHeroesPendingMapEventEndExecution.TryGetValue(playerClanId, out var pendingExecutions))
        {
            pendingExecutions = new List<string>();
            Data.PlayerClanHeroesPendingMapEventEndExecution[playerClanId] = pendingExecutions;
        }
        if (!pendingExecutions.Contains(heroId))
            pendingExecutions.Add(heroId);
    }

    public void RemovePendingMapEventEndExecution(string playerClanId, string heroId)
    {
        if (Data.PlayerClanHeroesPendingMapEventEndExecution.TryGetValue(playerClanId, out var pendingExecutions))
            pendingExecutions.Remove(heroId);
    }

    public bool RemovePendingMapEventEndExecutionsForHero(string heroId)
    {
        bool wasPending = false;
        foreach (var pendingExecutions in Data.PlayerClanHeroesPendingMapEventEndExecution.Values)
        {
            if (pendingExecutions.Remove(heroId))
                wasPending = true;
        }
        return wasPending;
    }

    public bool IsPendingExecution(string heroId)
    {
        return Data.PlayerClanPendingSettlementExecutions.Values.Any(pendingExecutions => pendingExecutions.ContainsKey(heroId)) ||
            Data.PlayerClanHeroesPendingMapEventEndExecution.Values.Any(pendingExecutions => pendingExecutions.Contains(heroId));
    }

    public void RemovePendingExecutions(string heroId)
    {
        RemovePendingMapEventEndExecutionsForHero(heroId);

        foreach (var pendingExecutions in Data.PlayerClanPendingSettlementExecutions.Values)
            pendingExecutions.Remove(heroId);
    }
}
