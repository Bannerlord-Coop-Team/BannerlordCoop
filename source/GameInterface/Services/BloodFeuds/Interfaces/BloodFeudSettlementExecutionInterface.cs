using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// The countdowns a feuded clan runs to execute a player clan member held in its settlement, vanilla's
/// <c>ExecutionCampaignBehavior._pendingClanMemberSettlementExecutions</c> for every player clan, from start to execution or cancel.
/// </summary>
public interface IBloodFeudSettlementExecutionInterface : IGameAbstraction
{
    Clan ResolveExecutorClan(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero clanMember, Clan pendingClan);
    void UpdateExecutions(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans);
    void UpdateExecutions(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan);
    void MoveExecution(Hero hero, Clan oldClan);
    void StartExecution(BloodFeudPlayerClan playerClan, Hero clanMember, Clan capturerClan);
    bool RunPendingExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, Hero hero);
}

internal class BloodFeudSettlementExecutionInterface : IBloodFeudSettlementExecutionInterface
{
    private readonly ISessionBloodFeudPlayerDataInterface store;
    private readonly IBloodFeudPlayerClanInterface playerClanInterface;
    private readonly IObjectManager objectManager;

    public BloodFeudSettlementExecutionInterface(ISessionBloodFeudPlayerDataInterface store, IBloodFeudPlayerClanInterface playerClanInterface, IObjectManager objectManager)
    {
        this.store = store;
        this.playerClanInterface = playerClanInterface;
        this.objectManager = objectManager;
    }

    // The pending clan keeps the countdown while it still can, otherwise a feuded clan that owns the prison starts one
    public Clan ResolveExecutorClan(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero clanMember, Clan pendingClan)
    {
        Settlement prison = clanMember.PartyBelongedToAsPrisoner?.Settlement;
        if (prison == null) return null;
        if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, clanMember.PartyBelongedToAsPrisoner, clanMember)) return null;

        bool pendingClanCanStillExecute = pendingClan != null && !pendingClan.IsEliminated &&
            prison.OwnerClan.MapFaction == pendingClan.MapFaction && store.HasBloodFeud(playerClan.ClanId, pendingClan);
        if (pendingClanCanStillExecute) return pendingClan;

        return store.HasBloodFeud(playerClan.ClanId, prison.OwnerClan) ? prison.OwnerClan : null;
    }

    public void UpdateExecutions(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans)
    {
        foreach (var playerClan in playerClans.Values)
        {
            UpdateExecutions(playerClans, playerClan);
        }
    }

    public void UpdateExecutions(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan)
    {
        foreach (Hero hero in playerClan.Clan.Heroes.ToList())
        {
            if (!hero.IsPlayerHero())
            {
                UpdateExecution(playerClans, playerClan, hero);
            }
        }
    }

    // A settlement execution follows the hero's clan, so it only carries over when the new clan would run the same countdown
    public void MoveExecution(Hero hero, Clan oldClan)
    {
        if (!objectManager.TryGetId(hero, out var heroId)) return;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        bool isClanMember = playerClanInterface.TryGetPlayerClan(playerClans, hero.Clan, out var newPlayerClan) && !hero.IsPlayerHero();

        if (store.TryGetPendingSettlementExecution(heroId, out var pendingExecution))
        {
            // DestroyClanAction can have unregistered the capturer clan, which ends the execution
            objectManager.TryGetObject<Clan>(pendingExecution.CapturerClanId, out var capturerClan);
            bool carriesOver = isClanMember && capturerClan != null && ResolveExecutorClan(playerClans, newPlayerClan, hero, capturerClan) == capturerClan;
            if (carriesOver)
            {
                // A joining player is still in the old clan while their companions move, so they keep this countdown without a cancel
                StartExecution(newPlayerClan, hero, capturerClan, pendingExecution.ExecutionDateTicks);
                return;
            }

            CancelExecution(playerClans, oldClan, heroId, pendingExecution.CapturerClanId);
        }

        if (isClanMember) UpdateExecution(playerClans, newPlayerClan, hero);
    }

    // A running countdown keeps its date
    public void StartExecution(BloodFeudPlayerClan playerClan, Hero clanMember, Clan capturerClan)
    {
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId) || store.TryGetPendingSettlementExecution(clanMemberId, out _)) return;

        StartExecution(playerClan, clanMember, capturerClan, CampaignTime.DaysFromNow(ExecutionCampaignBehavior.DaysTillBloodFeudExecutionInSettlement).NumTicks);
    }

    // Returns whether a countdown is pending, which replaces the daily roll like vanilla's else
    public bool RunPendingExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, Hero hero)
    {
        if (!objectManager.TryGetId(hero, out var heroId) || !store.TryGetPendingSettlementExecution(heroId, out var pendingExecution)) return false;

        // DestroyClanAction unregisters the capturer clan, which leaves nobody to carry it out
        if (!objectManager.TryGetObject<Clan>(pendingExecution.CapturerClanId, out var capturerClan))
        {
            CancelExecution(playerClans, hero.Clan, heroId, pendingExecution.CapturerClanId);
        }
        else if (new CampaignTime(pendingExecution.ExecutionDateTicks).IsPast)
        {
            KillCharacterAction.ApplyByExecution(hero, capturerClan.Leader);
        }
        return true;
    }

    private void UpdateExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero clanMember)
    {
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;

        Clan pendingClan = null;
        // DestroyClanAction unregisters the capturer clan before its OnClanDestroyed reaches here, which ends the execution
        if (store.TryGetPendingSettlementExecution(clanMemberId, out var pendingExecution))
            objectManager.TryGetObject(pendingExecution.CapturerClanId, out pendingClan);

        Clan executorClan = ResolveExecutorClan(playerClans, playerClan, clanMember, pendingClan);
        if (executorClan != null && executorClan == pendingClan) return;

        if (pendingExecution != null) CancelExecution(playerClans, playerClan.Clan, clanMemberId, pendingExecution.CapturerClanId);
        if (executorClan != null) StartExecution(playerClan, clanMember, executorClan);
    }

    private void StartExecution(BloodFeudPlayerClan playerClan, Hero clanMember, Clan capturerClan, long executionDateTicks)
    {
        Settlement settlement = clanMember.PartyBelongedToAsPrisoner.Settlement;
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;
        if (!objectManager.TryGetIdWithLogging(capturerClan, out var capturerClanId)) return;
        if (!objectManager.TryGetIdWithLogging(settlement, out var settlementId)) return;

        store.AddPendingSettlementExecution(clanMemberId, new PendingSettlementExecution(capturerClanId, executionDateTicks));

        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionStarted(clanMemberId, capturerClanId, settlementId, executionDateTicks));
    }

    // The clan the hero was in when the countdown ran hears about it, if players are still in it
    private void CancelExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, Clan clan, string clanMemberId, string capturerClanId)
    {
        store.RemovePendingSettlementExecution(clanMemberId);

        if (playerClanInterface.TryGetPlayerClan(playerClans, clan, out var playerClan))
        {
            playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionCancelled(clanMemberId, capturerClanId));
        }
    }
}
