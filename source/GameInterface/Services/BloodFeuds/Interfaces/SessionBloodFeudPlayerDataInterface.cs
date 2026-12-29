using GameInterface.CoopSessionData;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.ObjectManager;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Owns <see cref="BloodFeudPlayerData"/>, the blood feuds kept per player clan and the pending executions kept per hero.
/// Feuds go out as copies, so they only change through <see cref="SetBloodFeud"/> and <see cref="CountExecution"/>.
/// </summary>
public interface ISessionBloodFeudPlayerDataInterface : IGameAbstraction
{
    bool HasBloodFeud(string playerClanId, Clan clan);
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

    private BloodFeudPlayerData Data => coopSessionProvider.CoopSession.BloodFeudPlayerData;

    public SessionBloodFeudPlayerDataInterface(ICoopSessionProvider coopSessionProvider, IObjectManager objectManager)
    {
        this.coopSessionProvider = coopSessionProvider;
        this.objectManager = objectManager;
    }

    public bool HasBloodFeud(string playerClanId, Clan clan)
    {
        return TryGetStoredBloodFeud(playerClanId, clan, out var feud) && feud.HasBloodFeud;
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
