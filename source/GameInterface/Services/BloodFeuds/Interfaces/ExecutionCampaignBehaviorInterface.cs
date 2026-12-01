using Common.Logging;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Interfaces;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;

namespace GameInterface.Services.BloodFeuds.Interfaces;

/// <summary>
/// Server side <see cref="ExecutionCampaignBehavior"/> listeners and feud changes, with the feuds kept per player clan by <see cref="ISessionBloodFeudPlayerDataInterface"/>.
/// The server's clan blood feud fields stay unset, each client mirrors only its own clan's feuds through <see cref="IBloodFeudClientInterface"/>.
/// </summary>
public interface IExecutionCampaignBehaviorInterface : IGameAbstraction
{
    void OnPrisonerDonatedToSettlement(MobileParty oldOwner, FlattenedTroopRoster prisonerRoster);
    void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail);
    void OnHeroRelationChanged(Hero effectiveHero, Hero effectiveHeroGainedRelationWith);
    void OnHeroTakenPrisoner(PartyBase capturer, Hero prisoner);
    void OnHeroChangedClan(Hero hero, Clan oldClan);
    void UpdateAllPlayerClanMemberExecutionStates();
    void DailyTickHero(Hero hero);
    void QuarterHourlyTick();
    void CanHeroBeReleased(Hero hero, ref bool result);
    void SettleBloodFeudByRansomPayment(Hero playerHero, Clan clan, int bloodMoney);
    bool CanSettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan);
    void SettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan);
}

internal class ExecutionCampaignBehaviorInterface : IExecutionCampaignBehaviorInterface
{
    private static readonly ILogger Logger = LogManager.GetLogger<ExecutionCampaignBehaviorInterface>();

    // Vanilla QuarterHourlyTick's chance a clan party executes a held lord once its battle is over
    private const float MapEventEndExecutionChance = 0.125f;
    // Vanilla conversation_ransom_broker_end_feud_on_consequence's relation with the clan leader after paying
    private const int RelationAfterRansom = -49;

    private readonly ISessionBloodFeudPlayerDataInterface store;
    private readonly IBloodFeudPlayerClanInterface playerClanInterface;
    private readonly IBloodFeudRules rules;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IPlayerMessageInterface playerMessageInterface;

    public ExecutionCampaignBehaviorInterface(
        ISessionBloodFeudPlayerDataInterface store,
        IBloodFeudPlayerClanInterface playerClanInterface,
        IBloodFeudRules rules,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IPlayerMessageInterface playerMessageInterface)
    {
        this.store = store;
        this.playerClanInterface = playerClanInterface;
        this.rules = rules;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.playerMessageInterface = playerMessageInterface;
    }

    public void OnPrisonerDonatedToSettlement(MobileParty oldOwner, FlattenedTroopRoster prisonerRoster)
    {
        Clan feudedClan = oldOwner.ActualClan;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        // Players decide what happens to the captives their clan holds
        if (playerClanInterface.TryGetPlayerClan(playerClans, feudedClan, out _)) return;

        foreach (var playerClan in playerClans.Values)
        {
            if (!store.HasBloodFeud(playerClan.ClanId, feudedClan)) continue;

            foreach (CharacterObject troop in prisonerRoster.Troops)
            {
                Hero prisoner = troop.HeroObject;
                if (!troop.IsHero || prisoner.IsPlayerHero() || prisoner.Clan != playerClan.Clan) continue;
                if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, prisoner.PartyBelongedToAsPrisoner, prisoner)) continue;
                if (!objectManager.TryGetIdWithLogging(prisoner, out var prisonerId) || store.TryGetPendingSettlementExecution(prisonerId, out _)) continue;

                StartClanMemberExecutionAtSettlement(playerClan, prisoner, feudedClan);
            }
        }
    }

    public void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail)
    {
        if (detail == KillCharacterAction.KillCharacterActionDetail.Executed && victim.Clan != null && killer?.Clan != null)
        {
            var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
            StartFeudsFromExecution(playerClans, victim, killer);
            // Counted after every feud started, so a feud between two player clans already exists on both sides
            CountExecution(playerClans, victim, killer);
        }

        if (objectManager.TryGetId(victim, out var victimId))
            store.RemovePendingExecutions(victimId);
    }

    public void OnHeroRelationChanged(Hero effectiveHero, Hero effectiveHeroGainedRelationWith)
    {
        Clan effectiveClan = effectiveHero.Clan;
        Clan gainedRelationWithClan = effectiveHeroGainedRelationWith.Clan;
        if (effectiveClan == null || gainedRelationWithClan == null) return;
        if (effectiveClan.GetRelationWithClan(gainedRelationWithClan) < ExecutionCampaignBehavior.BloodFeudEndRelationLevel) return;

        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        foreach (var playerClan in playerClans.Values)
        {
            if (effectiveClan != playerClan.Clan && gainedRelationWithClan != playerClan.Clan) continue;

            if (store.HasBloodFeud(playerClan.ClanId, effectiveClan))
            {
                ChangeBloodFeudState(playerClans, playerClan, effectiveClan, executedHero: null, BloodFeudChangeDetail.SettledByRelationIncrease);
            }
            else if (store.HasBloodFeud(playerClan.ClanId, gainedRelationWithClan))
            {
                ChangeBloodFeudState(playerClans, playerClan, gainedRelationWithClan, executedHero: null, BloodFeudChangeDetail.SettledByRelationIncrease);
            }
        }
    }

    public void OnHeroTakenPrisoner(PartyBase capturer, Hero prisoner)
    {
        Hero capturerLeader = capturer?.LeaderHero;
        if (capturerLeader == null) return;

        // PlayerCaptivityServerHandler rolls a captured player's execution
        if (prisoner.IsPlayerHero()) return;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, capturer, prisoner)) return;

        if (!objectManager.TryGetIdWithLogging(prisoner, out var prisonerId)) return;

        // Kept under the prisoner, so the captor's clan feud is checked again when it's used
        if (playerClanInterface.HasBloodFeud(playerClans, capturerLeader.Clan, prisoner.Clan))
        {
            store.AddPendingMapEventEndExecution(prisonerId);
        }

        if (!playerClanInterface.TryGetPlayerClan(playerClans, prisoner.Clan, out var prisonerPlayerClan)) return;
        if (!store.HasBloodFeud(prisonerPlayerClan.ClanId, capturerLeader.Clan)) return;
        if (!objectManager.TryGetIdWithLogging(capturerLeader.Clan, out var feudedClanId)) return;

        playerClanInterface.SendToClan(prisonerPlayerClan, new NetworkNotifyBloodFeudClanMemberCaptured(prisonerId, feudedClanId));
    }

    public void OnHeroChangedClan(Hero hero, Clan oldClan)
    {
        MoveSettlementExecution(hero, oldClan);

        if (!playerManager.TryGetPlayer(hero, out var player)) return;

        Dictionary<string, BloodFeudData> feuds = null;
        Dictionary<string, PendingSettlementExecution> pendingExecutions = null;
        if (hero.Clan != null && objectManager.TryGetIdWithLogging(hero.Clan, out var clanId))
        {
            feuds = store.GetBloodFeuds(clanId);
            pendingExecutions = store.GetPendingSettlementExecutions(hero.Clan);
        }

        playerClanInterface.SendToPlayer(player, new NetworkUpdateBloodFeuds(feuds, pendingExecutions));
    }

    public void UpdateAllPlayerClanMemberExecutionStates()
    {
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        foreach (var playerClan in playerClans.Values)
        {
            UpdateAllPlayerClanMemberExecutionStates(playerClans, playerClan);
        }
    }

    public void DailyTickHero(Hero hero)
    {
        PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, captorParty, hero)) return;
        if (!objectManager.TryGetId(hero, out var heroId)) return;

        // A pending settlement execution replaces the daily roll, like vanilla's else
        if (store.TryGetPendingSettlementExecution(heroId, out var pendingExecution))
        {
            // DestroyClanAction unregisters the capturer clan, which leaves nobody to carry it out
            if (!objectManager.TryGetObject<Clan>(pendingExecution.CapturerClanId, out var capturerClan))
            {
                store.RemovePendingSettlementExecution(heroId);
            }
            else if (new CampaignTime(pendingExecution.ExecutionDateTicks).IsPast)
            {
                KillCharacterAction.ApplyByExecution(hero, capturerClan.Leader);
            }
            return;
        }

        if (hero.IsPlayerHero() || captorParty == null) return;

        if (!playerClanInterface.TryGetPlayerClan(playerClans, hero.Clan, out var playerClan)) return;

        Hero executor = captorParty.IsMobile ? captorParty.LeaderHero : captorParty.Settlement.OwnerClan.Leader;
        if (executor == null) return;

        bool hasBloodFeud = store.HasBloodFeud(playerClan.ClanId, executor.Clan);
        int relation = executor.Clan.GetRelationWithClan(hero.Clan);
        int mercy = executor.GetTraitLevel(DefaultTraits.Mercy);
        if (MBRandom.RandomFloat <= rules.PlayerClanMemberExecutionChance(hasBloodFeud, hero.CaptivityStartTime.ElapsedDaysUntilNow, relation, mercy))
        {
            KillCharacterAction.ApplyByExecution(hero, executor);
        }
    }

    public void QuarterHourlyTick()
    {
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        foreach (var heroId in store.GetPendingMapEventEndExecutions())
        {
            if (!objectManager.TryGetObjectWithLogging<Hero>(heroId, out var hero))
            {
                store.RemovePendingMapEventEndExecution(heroId);
                continue;
            }

            PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
            Hero captor = captorParty?.LeaderHero;
            if (!hero.IsPrisoner || captor == null || captorParty.MapEvent != null) continue;
            if (!playerClanInterface.HasBloodFeud(playerClans, captor.Clan, hero.Clan)) continue;
            if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, captorParty, hero)) continue;
            if (MBRandom.RandomFloat > MapEventEndExecutionChance) continue;

            KillCharacterAction.ApplyByExecution(hero, captor);
            // Vanilla breaks after one execution, so at most one happens per tick
            return;
        }
    }

    public void CanHeroBeReleased(Hero hero, ref bool result)
    {
        PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        // A captive nothing executes automatically, by the host's config or because players hold them, stays releasable, otherwise they'd be held for good
        if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, captorParty, hero)) return;
        if (!objectManager.TryGetId(hero, out var heroId)) return;

        if (store.TryGetPendingSettlementExecution(heroId, out _))
        {
            result = false;
            return;
        }

        if (!hero.IsPrisoner || captorParty?.IsMobile != true || captorParty.LeaderHero == null) return;

        if (store.GetPendingMapEventEndExecutions().Contains(heroId) && playerClanInterface.HasBloodFeud(playerClans, captorParty.LeaderHero.Clan, hero.Clan))
        {
            result = false;
            return;
        }

        if (playerClanInterface.HasBloodFeud(playerClans, hero.Clan, captorParty.MobileParty.ActualClan))
        {
            result = false;
        }
    }

    public void SettleBloodFeudByRansomPayment(Hero playerHero, Clan clan, int bloodMoney)
    {
        // Ending a feud is the clan's decision, vanilla's player always leads their clan
        if (!playerHero.IsClanLeader)
        {
            playerMessageInterface.SendInformationMessageToHero(playerHero, GameTexts.FindText("str_coop_clan_blood_feud_leader_only").ToString());
            return;
        }
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        if (!playerClanInterface.TryGetPlayerClan(playerClans, playerHero.Clan, out var playerClan)) return;
        // Player clans end their feuds with each other by agreement in a trade
        if (playerClanInterface.TryGetPlayerClan(playerClans, clan, out _)) return;
        if (!store.TryGetBloodFeud(playerClan.ClanId, clan, out var feud) || !feud.HasBloodFeud) return;

        // The client priced it from its last counts, which an execution since can have changed, and vanilla's dialog has already said it's done
        int serverBloodMoney = rules.BloodMoney(feud);
        if (bloodMoney != serverBloodMoney)
        {
            playerMessageInterface.SendInformationMessageToHero(playerHero, GameTexts.FindText("str_coop_blood_feud_blood_money_changed")
                .SetTextVariable("CLAN", clan.Name).SetTextVariable("BLOOD_MONEY", serverBloodMoney).ToString());
            return;
        }
        if (playerHero.Gold < bloodMoney)
        {
            Logger.Warning("{Hero} can't pay the {BloodMoney} blood money to end the feud with {Clan}, they have {Gold}", playerHero.Name, bloodMoney, clan.Name, playerHero.Gold);
            playerMessageInterface.SendInformationMessageToHero(playerHero, GameTexts.FindText("str_coop_blood_feud_not_enough_gold")
                .SetTextVariable("CLAN", clan.Name).ToString());
            return;
        }

        GiveGoldAction.ApplyBetweenCharacters(playerHero, null, bloodMoney);
        ChangeBloodFeudState(playerClans, playerClan, clan, executedHero: null, BloodFeudChangeDetail.SettledByRansomPayment);
        ChangeRelationAction.SetRelationBetweenHeroes(playerClan.Clan.Leader, clan.Leader, RelationAfterRansom);
    }

    public bool CanSettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan)
    {
        return playerClanInterface.HasBloodFeud(playerClan, otherPlayerClan);
    }

    // The trade checks CanSettleBloodFeudByAgreement before it applies anything
    public void SettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan)
    {
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        if (!playerClanInterface.TryGetPlayerClan(playerClans, playerClan, out var feudingPlayerClan)) return;

        ChangeBloodFeudState(playerClans, feudingPlayerClan, otherPlayerClan, executedHero: null, BloodFeudChangeDetail.SettledByAgreement);
    }

    private void StartFeudsFromExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, Hero victim, Hero killer)
    {
        // The executing clan goes first, so a feud between two player clans starts from the executing side like vanilla
        foreach (var playerClan in playerClans.Values.OrderByDescending(playerClan => playerClan.Clan == killer.Clan))
        {
            if (killer.Clan == playerClan.Clan && killer.IsPlayerHero())
            {
                OnPlayerExecutedHero(playerClans, playerClan, victim);
            }
            else if (victim.Clan == playerClan.Clan)
            {
                OnPlayerClanMemberExecuted(playerClans, playerClan, victim, killer);
            }
            else if (killer.Clan == playerClan.Clan && store.HasBloodFeud(playerClan.ClanId, victim.Clan))
            {
                OnPlayerMemberExecutedAHero(playerClan, victim, killer);
            }
        }
    }

    private void CountExecution(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, Hero victim, Hero killer)
    {
        foreach (var playerClan in playerClans.Values)
        {
            if (killer.Clan == playerClan.Clan && store.CountExecution(playerClan.ClanId, victim.Clan, executedByPlayerClan: true))
            {
                SendBloodFeuds(playerClan);
            }
            else if (victim.Clan == playerClan.Clan && store.CountExecution(playerClan.ClanId, killer.Clan, executedByPlayerClan: false))
            {
                SendBloodFeuds(playerClan);
            }
        }
    }

    private void OnPlayerExecutedHero(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero victim)
    {
        // Executing a clan's last lord destroys the clan before this runs, which leaves no clan to feud with
        if (victim.Clan.IsEliminated) return;
        // KillCharacterActionPatches charges the trait penalty, before DestroyClanAction can unregister the victim's clan
        if (!store.HasBloodFeud(playerClan.ClanId, victim.Clan))
        {
            ChangeBloodFeudState(playerClans, playerClan, victim.Clan, victim, BloodFeudChangeDetail.StartedByPlayerExecuteAHero);
        }
    }

    private void OnPlayerClanMemberExecuted(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero executedHero, Hero executor)
    {
        if (!store.HasBloodFeud(playerClan.ClanId, executor.Clan))
        {
            ChangeBloodFeudState(playerClans, playerClan, executor.Clan, executedHero, BloodFeudChangeDetail.StartedByAIExecutePlayerRelative);
        }

        if (executedHero.IsPlayerHero()) return;
        if (!objectManager.TryGetIdWithLogging(executedHero, out var executedHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(executor, out var executorId)) return;

        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudClanMemberExecuted(executedHeroId, executorId));
    }

    private void OnPlayerMemberExecutedAHero(BloodFeudPlayerClan playerClan, Hero heroToExecute, Hero clanMember)
    {
        if (!objectManager.TryGetIdWithLogging(heroToExecute, out var executedHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;

        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudLordExecuted(executedHeroId, clanMemberId));
    }

    // ChangeBloodFeudStateAction.ApplyInternal for one player clan
    private void ChangeBloodFeudState(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Clan clanWithFeud, Hero executedHero, BloodFeudChangeDetail detail)
    {
        if (!objectManager.TryGetIdWithLogging(clanWithFeud, out var clanWithFeudId)) return;

        bool hasBloodFeud = IsBloodFeudStart(detail);
        int penalizedClanCount = hasBloodFeud ? ApplyBloodFeudStartRelationPenalties(playerClan, clanWithFeud, executedHero) : 0;

        ApplyBloodFeudState(playerClans, playerClan, clanWithFeudId, detail, penalizedClanCount);

        // A feud between two player clans is one feud, so the other clan starts or ends it too
        if (!playerClanInterface.TryGetPlayerClan(playerClans, clanWithFeud, out var otherPlayerClan)) return;
        bool otherClanAlreadyInState = store.HasBloodFeud(otherPlayerClan.ClanId, playerClan.Clan) == hasBloodFeud;
        if (otherClanAlreadyInState) return;

        ApplyBloodFeudState(playerClans, otherPlayerClan, playerClan.ClanId, GetOtherSideDetail(detail), penalizedClanCount: 0);
    }

    private static int ApplyBloodFeudStartRelationPenalties(BloodFeudPlayerClan playerClan, Clan clanWithFeud, Hero executedHero)
    {
        Hero playerClanLeader = playerClan.Clan.Leader;
        ChangeRelationAction.SetRelationBetweenHeroes(playerClanLeader, clanWithFeud.Leader, Campaign.Current.Models.DiplomacyModel.MinRelationLimit);

        int penalizedClanCount = 0;
        foreach (Clan clan in Clan.All)
        {
            if (clan == playerClan.Clan) continue;

            int relationPenalty = ExecutionCampaignBehavior.GetBloodFeudStartRelationPenaltyToOtherClan(executedHero, clan);
            if (relationPenalty == 0) continue;

            ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerClanLeader, clan.Leader, relationPenalty, showQuickNotification: false);
            penalizedClanCount++;
        }
        return penalizedClanCount;
    }

    // ChangeBloodFeudStateAction's clan fields and OnBloodFeudStateChanged for one player clan
    private void ApplyBloodFeudState(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, string clanId, BloodFeudChangeDetail detail, int penalizedClanCount)
    {
        bool hasBloodFeud = IsBloodFeudStart(detail);
        // Paying or agreeing starts over, while a relation increase keeps the counts like vanilla
        bool clearExecutionCounts = detail == BloodFeudChangeDetail.SettledByRansomPayment || detail == BloodFeudChangeDetail.SettledByAgreement;
        store.SetBloodFeud(playerClan.ClanId, clanId, hasBloodFeud, clearExecutionCounts);
        SendBloodFeuds(playerClan);
        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudStateChanged(clanId, hasBloodFeud, detail, penalizedClanCount));
        UpdateAllPlayerClanMemberExecutionStates(playerClans, playerClan);
    }

    private static bool IsBloodFeudStart(BloodFeudChangeDetail detail)
    {
        return detail == BloodFeudChangeDetail.StartedByPlayerExecuteAHero || detail == BloodFeudChangeDetail.StartedByAIExecutePlayerRelative;
    }

    private static BloodFeudChangeDetail GetOtherSideDetail(BloodFeudChangeDetail detail)
    {
        return detail switch
        {
            BloodFeudChangeDetail.StartedByPlayerExecuteAHero => BloodFeudChangeDetail.StartedByAIExecutePlayerRelative,
            BloodFeudChangeDetail.StartedByAIExecutePlayerRelative => BloodFeudChangeDetail.StartedByPlayerExecuteAHero,
            _ => detail,
        };
    }

    // A settlement execution follows the hero's clan, so it only carries over when the new clan also feuds with the capturer
    private void MoveSettlementExecution(Hero hero, Clan oldClan)
    {
        if (!objectManager.TryGetId(hero, out var heroId)) return;
        var playerClans = playerClanInterface.GroupPlayersByCurrentClan();
        bool isClanMember = playerClanInterface.TryGetPlayerClan(playerClans, hero.Clan, out var newPlayerClan) && !hero.IsPlayerHero();

        if (!store.TryGetPendingSettlementExecution(heroId, out var pendingExecution))
        {
            if (isClanMember) UpdateClanMemberExecutionState(playerClans, newPlayerClan, hero);
            return;
        }

        // DestroyClanAction can have unregistered the capturer clan, which ends the execution
        if (isClanMember && hero.PartyBelongedToAsPrisoner?.Settlement != null &&
            objectManager.TryGetObject<Clan>(pendingExecution.CapturerClanId, out var capturerClan) && store.HasBloodFeud(newPlayerClan.ClanId, capturerClan))
        {
            // A joining player is still in the old clan while their companions move, so they keep this countdown without a cancel
            StartClanMemberExecutionAtSettlement(newPlayerClan, hero, capturerClan, pendingExecution.ExecutionDateTicks);
            return;
        }

        store.RemovePendingSettlementExecution(heroId);
        if (playerClanInterface.TryGetPlayerClan(playerClans, oldClan, out var oldPlayerClan))
        {
            playerClanInterface.SendToClan(oldPlayerClan, new NetworkNotifyBloodFeudSettlementExecutionCancelled(heroId, pendingExecution.CapturerClanId));
        }

        if (isClanMember) UpdateClanMemberExecutionState(playerClans, newPlayerClan, hero);
    }

    private void UpdateAllPlayerClanMemberExecutionStates(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan)
    {
        bool hasBloodFeud = store.GetBloodFeuds(playerClan.ClanId).Values.Any(feud => feud.HasBloodFeud);
        bool hasPendingExecution = store.GetPendingSettlementExecutions(playerClan.Clan).Count > 0;
        if (!hasBloodFeud && !hasPendingExecution) return;

        foreach (Hero hero in playerClan.Clan.Heroes.ToList())
        {
            if (!hero.IsPlayerHero())
            {
                UpdateClanMemberExecutionState(playerClans, playerClan, hero);
            }
        }
    }

    private void UpdateClanMemberExecutionState(IReadOnlyDictionary<Clan, BloodFeudPlayerClan> playerClans, BloodFeudPlayerClan playerClan, Hero clanMember)
    {
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;

        Clan pendingClan = null;
        if (store.TryGetPendingSettlementExecution(clanMemberId, out var pendingExecution))
        {
            // DestroyClanAction unregisters the capturer clan before its OnClanDestroyed reaches here
            if (!objectManager.TryGetObject(pendingExecution.CapturerClanId, out pendingClan))
                CancelClanMemberExecutionAtSettlement(playerClan, clanMemberId, pendingExecution.CapturerClanId);
        }

        if (!playerClanInterface.CanBeExecutedAutomatically(playerClans, clanMember.PartyBelongedToAsPrisoner, clanMember) ||
            !GetClanMemberCurrentExecutionData(playerClan, clanMember, pendingClan, out var currentExecutorClan))
        {
            if (pendingClan != null) CancelClanMemberExecutionAtSettlement(playerClan, clanMemberId, pendingExecution.CapturerClanId);
            return;
        }

        if (pendingClan == currentExecutorClan) return;

        if (pendingClan != null) CancelClanMemberExecutionAtSettlement(playerClan, clanMemberId, pendingExecution.CapturerClanId);
        StartClanMemberExecutionAtSettlement(playerClan, clanMember, currentExecutorClan);
    }

    private bool GetClanMemberCurrentExecutionData(BloodFeudPlayerClan playerClan, Hero hero, Clan pendingClan, out Clan currentExecutorClan)
    {
        currentExecutorClan = null;
        Settlement prison = hero.PartyBelongedToAsPrisoner?.Settlement;

        bool pendingClanCanStillExecute = pendingClan != null && store.HasBloodFeud(playerClan.ClanId, pendingClan) &&
            prison?.OwnerClan.MapFaction == pendingClan.MapFaction && !pendingClan.IsEliminated;
        if (pendingClanCanStillExecute)
        {
            currentExecutorClan = pendingClan;
            return true;
        }

        if (prison != null && store.HasBloodFeud(playerClan.ClanId, prison.OwnerClan))
        {
            currentExecutorClan = prison.OwnerClan;
            return true;
        }

        return false;
    }

    private void StartClanMemberExecutionAtSettlement(BloodFeudPlayerClan playerClan, Hero clanMember, Clan clanWithFeud, long? movedExecutionDateTicks = null)
    {
        Settlement settlement = clanMember.PartyBelongedToAsPrisoner.Settlement;
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;
        if (!objectManager.TryGetIdWithLogging(clanWithFeud, out var clanId)) return;
        if (!objectManager.TryGetIdWithLogging(settlement, out var settlementId)) return;

        long executionDateTicks = movedExecutionDateTicks ?? CampaignTime.DaysFromNow(ExecutionCampaignBehavior.DaysTillBloodFeudExecutionInSettlement).NumTicks;
        store.AddPendingSettlementExecution(clanMemberId, new PendingSettlementExecution(clanId, executionDateTicks));

        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionStarted(clanMemberId, clanId, settlementId, executionDateTicks));
    }

    private void CancelClanMemberExecutionAtSettlement(BloodFeudPlayerClan playerClan, string clanMemberId, string capturerClanId)
    {
        store.RemovePendingSettlementExecution(clanMemberId);

        playerClanInterface.SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionCancelled(clanMemberId, capturerClanId));
    }

    private void SendBloodFeuds(BloodFeudPlayerClan playerClan)
    {
        playerClanInterface.SendToClan(playerClan, new NetworkUpdateBloodFeuds(store.GetBloodFeuds(playerClan.ClanId)));
    }
}
