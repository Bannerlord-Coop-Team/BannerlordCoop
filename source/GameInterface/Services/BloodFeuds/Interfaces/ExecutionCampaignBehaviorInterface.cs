using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.BloodFeuds.Data;
using GameInterface.Services.BloodFeuds.Messages;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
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
using static TaleWorlds.CampaignSystem.Actions.ChangeBloodFeudStateAction;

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
    void OnHeroChangedClan(Hero hero);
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
    private readonly IBloodFeudRules rules;
    private readonly IObjectManager objectManager;
    private readonly IPlayerManager playerManager;
    private readonly IPlayerMessageInterface playerMessageInterface;
    private readonly INetwork network;

    public ExecutionCampaignBehaviorInterface(
        ISessionBloodFeudPlayerDataInterface store,
        IBloodFeudRules rules,
        IObjectManager objectManager,
        IPlayerManager playerManager,
        IPlayerMessageInterface playerMessageInterface,
        INetwork network)
    {
        this.store = store;
        this.rules = rules;
        this.objectManager = objectManager;
        this.playerManager = playerManager;
        this.playerMessageInterface = playerMessageInterface;
        this.network = network;
    }

    public void OnPrisonerDonatedToSettlement(MobileParty oldOwner, FlattenedTroopRoster prisonerRoster)
    {
        Clan feudedClan = oldOwner.ActualClan;
        var playerClans = store.GroupPlayersByCurrentClan();
        // Players decide what happens to the captives their clan holds
        if (playerClans.Any(playerClan => playerClan.Clan == feudedClan)) return;

        foreach (var playerClan in playerClans)
        {
            if (!store.HasBloodFeud(playerClan.ClanId, feudedClan)) continue;

            foreach (CharacterObject troop in prisonerRoster.Troops)
            {
                Hero prisoner = troop.HeroObject;
                if (!troop.IsHero || prisoner.IsPlayerHero() || prisoner.Clan != playerClan.Clan) continue;
                if (!HeroExecutionRules.IsExecutable(prisoner, out _)) continue;
                if (store.IsHeldByPlayers(prisoner.PartyBelongedToAsPrisoner, prisoner)) continue;
                if (TryGetPendingSettlementExecution(playerClan.ClanId, prisoner, out _)) continue;

                StartClanMemberExecutionAtSettlement(playerClan, prisoner, feudedClan);
            }
        }
    }

    public void OnHeroKilled(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail)
    {
        if (detail == KillCharacterAction.KillCharacterActionDetail.Executed && victim.Clan != null && killer?.Clan != null)
        {
            // The executing clan goes first, so a feud between two player clans starts from the executing side like vanilla
            var playerClans = store.GroupPlayersByCurrentClan().OrderByDescending(playerClan => playerClan.Clan == killer.Clan).ToList();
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

        foreach (var playerClan in store.GroupPlayersByCurrentClan())
        {
            if (effectiveClan != playerClan.Clan && gainedRelationWithClan != playerClan.Clan) continue;

            if (store.HasBloodFeud(playerClan.ClanId, effectiveClan))
            {
                ChangeBloodFeudState(playerClan, effectiveClan, executedHero: null, ChangeBloodFeudActionDetail.SettledByRelationIncrease);
            }
            else if (store.HasBloodFeud(playerClan.ClanId, gainedRelationWithClan))
            {
                ChangeBloodFeudState(playerClan, gainedRelationWithClan, executedHero: null, ChangeBloodFeudActionDetail.SettledByRelationIncrease);
            }
        }
    }

    public void OnHeroTakenPrisoner(PartyBase capturer, Hero prisoner)
    {
        Hero capturerLeader = capturer?.LeaderHero;
        if (capturerLeader == null || store.IsHeldByPlayers(capturer, prisoner)) return;

        // PlayerCaptivityServerHandler rolls a captured player's execution
        if (prisoner.IsPlayerHero()) return;
        if (!HeroExecutionRules.IsExecutable(prisoner, out _)) return;

        foreach (var playerClan in store.GroupPlayersByCurrentClan())
        {
            if (capturerLeader.Clan == playerClan.Clan)
            {
                if (store.HasBloodFeud(playerClan.ClanId, prisoner.Clan) && objectManager.TryGetIdWithLogging(prisoner, out var prisonerId))
                    store.AddPendingMapEventEndExecution(playerClan.ClanId, prisonerId);
            }
            else if (prisoner.Clan == playerClan.Clan && store.HasBloodFeud(playerClan.ClanId, capturerLeader.Clan))
            {
                if (!objectManager.TryGetIdWithLogging(prisoner, out var prisonerId)) continue;
                if (!objectManager.TryGetIdWithLogging(capturerLeader.Clan, out var feudedClanId)) continue;

                SendToClan(playerClan, new NetworkNotifyBloodFeudClanMemberCaptured(prisonerId, feudedClanId));
            }
        }
    }

    public void OnHeroChangedClan(Hero hero)
    {
        MovePendingExecutions(hero);

        if (!playerManager.TryGetPlayer(hero, out var player)) return;

        Dictionary<string, BloodFeudData> feuds = null;
        Dictionary<string, PendingSettlementExecution> pendingExecutions = null;
        if (hero.Clan != null && objectManager.TryGetIdWithLogging(hero.Clan, out var clanId))
        {
            feuds = store.GetBloodFeuds(clanId);
            pendingExecutions = store.GetPendingSettlementExecutions(clanId);
        }

        SendToPlayer(player, new NetworkUpdateBloodFeuds(feuds, pendingExecutions));
    }

    public void UpdateAllPlayerClanMemberExecutionStates()
    {
        foreach (var playerClan in store.GroupPlayersByCurrentClan())
        {
            UpdateAllPlayerClanMemberExecutionStates(playerClan);
        }
    }

    public void DailyTickHero(Hero hero)
    {
        if (!HeroExecutionRules.IsExecutable(hero, out _)) return;
        if (!objectManager.TryGetId(hero, out var heroId)) return;

        // A pending settlement execution replaces the daily roll, like vanilla's else
        if (store.TryFindPendingSettlementExecution(heroId, out var pendingPlayerClanId, out var pendingExecution))
        {
            // DestroyClanAction unregisters the capturer clan, which leaves nobody to carry it out
            if (!objectManager.TryGetObject<Clan>(pendingExecution.CapturerClanId, out var capturerClan))
            {
                store.RemovePendingSettlementExecution(pendingPlayerClanId, heroId);
            }
            else if (new CampaignTime(pendingExecution.ExecutionDateTicks).IsPast)
            {
                KillCharacterAction.ApplyByExecution(hero, capturerClan.Leader);
            }
            return;
        }

        if (hero.IsPlayerHero() || hero.PartyBelongedToAsPrisoner == null) return;

        if (!store.TryGetPlayerClan(hero.Clan, out var playerClan)) return;

        PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
        if (store.IsHeldByPlayers(captorParty, hero)) return;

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
        foreach (var playerClan in store.GroupPlayersByCurrentClan())
        {
            foreach (var heroId in store.GetPendingMapEventEndExecutions(playerClan.ClanId))
            {
                if (!objectManager.TryGetObjectWithLogging<Hero>(heroId, out var hero))
                {
                    store.RemovePendingMapEventEndExecution(playerClan.ClanId, heroId);
                    continue;
                }
                if (!HeroExecutionRules.IsExecutable(hero, out _)) continue;

                PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
                Hero captor = captorParty?.LeaderHero;
                if (!hero.IsPrisoner || captor == null || captor.Clan != playerClan.Clan) continue;
                if (store.IsHeldByPlayers(captorParty, hero) || captorParty.MapEvent != null) continue;
                if (MBRandom.RandomFloat > MapEventEndExecutionChance) continue;

                KillCharacterAction.ApplyByExecution(hero, captor);
                // Vanilla breaks after one execution, so at most one happens per tick
                return;
            }
        }
    }

    public void CanHeroBeReleased(Hero hero, ref bool result)
    {
        // A captive the host's config never lets anyone execute stays releasable, otherwise they'd be held for good
        if (!HeroExecutionRules.IsExecutable(hero, out _)) return;
        if (!objectManager.TryGetId(hero, out var heroId)) return;

        PartyBase captorParty = hero.PartyBelongedToAsPrisoner;
        if (store.IsHeldByPlayers(captorParty, hero)) return;

        if (store.IsPendingExecution(heroId))
        {
            result = false;
            return;
        }

        if (!hero.IsPrisoner || captorParty?.IsMobile != true || captorParty.LeaderHero == null) return;

        Clan captorClan = captorParty.MobileParty.ActualClan;
        if (store.TryGetPlayerClan(hero.Clan, out var playerClan) && store.HasBloodFeud(playerClan.ClanId, captorClan))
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
        if (!store.TryGetPlayerClan(playerHero.Clan, out var playerClan)) return;
        // Player clans end their feuds with each other by agreement in a trade
        if (store.TryGetPlayerClan(clan, out _)) return;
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
        ChangeBloodFeudState(playerClan, clan, executedHero: null, ChangeBloodFeudActionDetail.SettledByRansomPayment);
        ChangeRelationAction.SetRelationBetweenHeroes(playerClan.Clan.Leader, clan.Leader, RelationAfterRansom);
    }

    public bool CanSettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan)
    {
        return store.TryGetPlayerClan(playerClan, out var feudingPlayerClan) && store.HasBloodFeud(feudingPlayerClan.ClanId, otherPlayerClan);
    }

    public void SettleBloodFeudByAgreement(Clan playerClan, Clan otherPlayerClan)
    {
        if (!CanSettleBloodFeudByAgreement(playerClan, otherPlayerClan) || !store.TryGetPlayerClan(playerClan, out var feudingPlayerClan)) return;

        // Vanilla has no agreement detail, and the ransom one also clears the execution counts
        ChangeBloodFeudState(feudingPlayerClan, otherPlayerClan, executedHero: null, ChangeBloodFeudActionDetail.SettledByRansomPayment, settledByAgreement: true);
    }

    private void StartFeudsFromExecution(List<BloodFeudPlayerClan> playerClans, Hero victim, Hero killer)
    {
        foreach (var playerClan in playerClans)
        {
            if (killer.Clan == playerClan.Clan && killer.IsPlayerHero())
            {
                OnPlayerExecutedHero(playerClan, victim);
            }
            else if (victim.Clan == playerClan.Clan)
            {
                OnPlayerClanMemberExecuted(playerClan, victim, killer);
            }
            else if (killer.Clan == playerClan.Clan && store.HasBloodFeud(playerClan.ClanId, victim.Clan))
            {
                OnPlayerMemberExecutedAHero(playerClan, victim, killer);
            }
        }
    }

    private void CountExecution(List<BloodFeudPlayerClan> playerClans, Hero victim, Hero killer)
    {
        foreach (var playerClan in playerClans)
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

    private void OnPlayerExecutedHero(BloodFeudPlayerClan playerClan, Hero victim)
    {
        // Executing a clan's last lord destroys the clan before this runs, which leaves no clan to feud with
        if (victim.Clan.IsEliminated) return;
        // KillCharacterActionPatches charges the trait penalty, before DestroyClanAction can unregister the victim's clan
        if (!store.HasBloodFeud(playerClan.ClanId, victim.Clan))
        {
            ChangeBloodFeudState(playerClan, victim.Clan, victim, ChangeBloodFeudActionDetail.StartedByPlayerExecuteAHero);
        }
    }

    private void OnPlayerClanMemberExecuted(BloodFeudPlayerClan playerClan, Hero executedHero, Hero executor)
    {
        if (!store.HasBloodFeud(playerClan.ClanId, executor.Clan))
        {
            ChangeBloodFeudState(playerClan, executor.Clan, executedHero, ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative);
        }

        if (executedHero.IsPlayerHero()) return;
        if (!objectManager.TryGetIdWithLogging(executedHero, out var executedHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(executor, out var executorId)) return;

        SendToClan(playerClan, new NetworkNotifyBloodFeudClanMemberExecuted(executedHeroId, executorId));
    }

    private void OnPlayerMemberExecutedAHero(BloodFeudPlayerClan playerClan, Hero heroToExecute, Hero clanMember)
    {
        if (!objectManager.TryGetIdWithLogging(heroToExecute, out var executedHeroId)) return;
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;

        SendToClan(playerClan, new NetworkNotifyBloodFeudLordExecuted(executedHeroId, clanMemberId));
    }

    // ChangeBloodFeudStateAction.ApplyInternal for one player clan
    private void ChangeBloodFeudState(BloodFeudPlayerClan playerClan, Clan clanWithFeud, Hero executedHero, ChangeBloodFeudActionDetail detail, bool settledByAgreement = false)
    {
        if (!objectManager.TryGetIdWithLogging(clanWithFeud, out var clanWithFeudId)) return;

        bool hasBloodFeud = IsBloodFeudStart(detail);

        int penalizedClanCount = 0;
        if (hasBloodFeud)
        {
            Hero playerClanLeader = playerClan.Clan.Leader;
            ChangeRelationAction.SetRelationBetweenHeroes(playerClanLeader, clanWithFeud.Leader, Campaign.Current.Models.DiplomacyModel.MinRelationLimit);
            foreach (Clan clan in Clan.All)
            {
                if (clan == playerClan.Clan) continue;

                int relationPenalty = ExecutionCampaignBehavior.GetBloodFeudStartRelationPenaltyToOtherClan(executedHero, clan);
                if (relationPenalty == 0) continue;

                ChangeRelationAction.ApplyRelationChangeBetweenHeroes(playerClanLeader, clan.Leader, relationPenalty, showQuickNotification: false);
                penalizedClanCount++;
            }
        }

        ApplyBloodFeudState(playerClan, clanWithFeud, clanWithFeudId, detail, penalizedClanCount, settledByAgreement);

        // A feud between two player clans is one feud, so the other clan starts or ends it too
        if (!store.TryGetPlayerClan(clanWithFeud, out var otherPlayerClan)) return;
        bool otherClanAlreadyInState = store.HasBloodFeud(otherPlayerClan.ClanId, playerClan.Clan) == hasBloodFeud;
        if (otherClanAlreadyInState) return;

        ApplyBloodFeudState(otherPlayerClan, playerClan.Clan, playerClan.ClanId, GetOtherSideDetail(detail), penalizedClanCount: 0, settledByAgreement);
    }

    // ChangeBloodFeudStateAction's clan fields and OnBloodFeudStateChanged for one player clan
    private void ApplyBloodFeudState(BloodFeudPlayerClan playerClan, Clan clanWithFeud, string clanId, ChangeBloodFeudActionDetail detail, int penalizedClanCount, bool settledByAgreement)
    {
        bool hasBloodFeud = IsBloodFeudStart(detail);
        store.SetBloodFeud(playerClan.ClanId, clanId, hasBloodFeud, clearExecutionCounts: detail == ChangeBloodFeudActionDetail.SettledByRansomPayment);
        SendBloodFeuds(playerClan);
        SendToClan(playerClan, new NetworkNotifyBloodFeudStateChanged(clanId, hasBloodFeud, detail, penalizedClanCount, settledByAgreement));

        // Vanilla never drops these when a feud ends, but a feud the clan has settled shouldn't still execute that clan's lords
        if (!hasBloodFeud)
        {
            foreach (var heroId in store.GetPendingMapEventEndExecutions(playerClan.ClanId))
            {
                if (objectManager.TryGetObject<Hero>(heroId, out var hero) && hero.Clan == clanWithFeud)
                    store.RemovePendingMapEventEndExecution(playerClan.ClanId, heroId);
            }
        }

        UpdateAllPlayerClanMemberExecutionStates(playerClan);
    }

    private static bool IsBloodFeudStart(ChangeBloodFeudActionDetail detail)
    {
        return detail == ChangeBloodFeudActionDetail.StartedByPlayerExecuteAHero || detail == ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative;
    }

    private static ChangeBloodFeudActionDetail GetOtherSideDetail(ChangeBloodFeudActionDetail detail)
    {
        return detail switch
        {
            ChangeBloodFeudActionDetail.StartedByPlayerExecuteAHero => ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative,
            ChangeBloodFeudActionDetail.StartedByAIExecutePlayerRelative => ChangeBloodFeudActionDetail.StartedByPlayerExecuteAHero,
            _ => detail,
        };
    }

    // Pending executions are kept under a player clan, so a hero who changes clan takes them along or they end
    private void MovePendingExecutions(Hero hero)
    {
        if (!objectManager.TryGetId(hero, out var heroId)) return;
        var playerClans = store.GroupPlayersByCurrentClan();
        var newPlayerClan = playerClans.FirstOrDefault(candidate => candidate.Clan == hero.Clan);

        MoveSettlementExecution(hero, heroId, newPlayerClan, playerClans);
        MovePrisonerExecutions(hero, newPlayerClan);
    }

    // The execution only stays pending when the new clan also feuds with the captor
    private void MoveSettlementExecution(Hero hero, string heroId, BloodFeudPlayerClan newPlayerClan, List<BloodFeudPlayerClan> playerClans)
    {
        PendingSettlementExecution movedExecution = null;
        if (store.TryFindPendingSettlementExecution(heroId, out var oldPlayerClanId, out var pendingExecution) && oldPlayerClanId != newPlayerClan?.ClanId)
        {
            store.RemovePendingSettlementExecution(oldPlayerClanId, heroId);
            movedExecution = pendingExecution;
        }

        Clan capturerClan = null;
        if (movedExecution != null && hero.PartyBelongedToAsPrisoner?.Settlement != null)
        {
            // DestroyClanAction can have unregistered the capturer clan, which ends the execution
            objectManager.TryGetObject(movedExecution.CapturerClanId, out capturerClan);
        }

        bool executionCarriesOver = newPlayerClan != null && !hero.IsPlayerHero() && capturerClan != null && store.HasBloodFeud(newPlayerClan.ClanId, capturerClan);
        // A joining player is still in the old clan while their companions move, and keeps a countdown that carries over
        var oldPlayerClan = playerClans.FirstOrDefault(candidate => candidate.ClanId == oldPlayerClanId);
        if (movedExecution != null && !executionCarriesOver && oldPlayerClan != null)
        {
            SendToClan(oldPlayerClan, new NetworkNotifyBloodFeudSettlementExecutionCancelled(heroId, movedExecution.CapturerClanId));
        }

        if (newPlayerClan == null || hero.IsPlayerHero()) return;

        if (executionCarriesOver)
        {
            StartClanMemberExecutionAtSettlement(newPlayerClan, hero, capturerClan, movedExecution.ExecutionDateTicks);
        }
        else
        {
            UpdateClanMemberExecutionState(newPlayerClan, hero);
        }
    }

    // After battle executions are kept under the captor's clan, so a party leader takes their prisoners' along
    private void MovePrisonerExecutions(Hero hero, BloodFeudPlayerClan newPlayerClan)
    {
        MobileParty party = hero.PartyBelongedTo;
        if (party?.LeaderHero != hero) return;

        foreach (var prisonerElement in party.PrisonRoster.GetTroopRoster())
        {
            Hero prisoner = prisonerElement.Character.HeroObject;
            if (prisoner == null || !objectManager.TryGetId(prisoner, out var prisonerId)) continue;
            if (!store.RemovePendingMapEventEndExecutionsForHero(prisonerId)) continue;

            if (newPlayerClan != null && store.HasBloodFeud(newPlayerClan.ClanId, prisoner.Clan))
                store.AddPendingMapEventEndExecution(newPlayerClan.ClanId, prisonerId);
        }
    }

    private void UpdateAllPlayerClanMemberExecutionStates(BloodFeudPlayerClan playerClan)
    {
        bool hasBloodFeud = store.GetBloodFeuds(playerClan.ClanId).Values.Any(feud => feud.HasBloodFeud);
        bool hasPendingExecution = store.GetPendingSettlementExecutions(playerClan.ClanId).Count > 0;
        if (!hasBloodFeud && !hasPendingExecution) return;

        foreach (Hero hero in playerClan.Clan.Heroes.ToList())
        {
            if (!hero.IsPlayerHero())
            {
                UpdateClanMemberExecutionState(playerClan, hero);
            }
        }
    }

    private void UpdateClanMemberExecutionState(BloodFeudPlayerClan playerClan, Hero clanMember)
    {
        Clan pendingClan = null;
        if (TryGetPendingSettlementExecution(playerClan.ClanId, clanMember, out var pendingExecution))
        {
            // DestroyClanAction unregisters the capturer clan before its OnClanDestroyed reaches here
            if (!objectManager.TryGetObject(pendingExecution.CapturerClanId, out pendingClan))
                CancelClanMemberExecutionAtSettlement(playerClan, clanMember, pendingExecution.CapturerClanId);
        }

        if (HeroExecutionRules.IsExecutable(clanMember, out _) &&
            GetClanMemberCurrentExecutionData(playerClan, clanMember, pendingClan, out var currentExecutorClan))
        {
            if (pendingClan == null)
            {
                StartClanMemberExecutionAtSettlement(playerClan, clanMember, currentExecutorClan);
            }
            else if (pendingClan != currentExecutorClan)
            {
                CancelClanMemberExecutionAtSettlement(playerClan, clanMember, pendingExecution.CapturerClanId);
                StartClanMemberExecutionAtSettlement(playerClan, clanMember, currentExecutorClan);
            }
        }
        else if (pendingClan != null)
        {
            CancelClanMemberExecutionAtSettlement(playerClan, clanMember, pendingExecution.CapturerClanId);
        }
    }

    private bool GetClanMemberCurrentExecutionData(BloodFeudPlayerClan playerClan, Hero hero, Clan pendingClan, out Clan currentExecutorClan)
    {
        currentExecutorClan = null;
        if (store.IsHeldByPlayers(hero.PartyBelongedToAsPrisoner, hero)) return false;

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
        store.AddPendingSettlementExecution(playerClan.ClanId, clanMemberId, new PendingSettlementExecution(clanId, executionDateTicks));

        SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionStarted(clanMemberId, clanId, settlementId, executionDateTicks));
    }

    private void CancelClanMemberExecutionAtSettlement(BloodFeudPlayerClan playerClan, Hero clanMember, string capturerClanId)
    {
        if (!objectManager.TryGetIdWithLogging(clanMember, out var clanMemberId)) return;

        store.RemovePendingSettlementExecution(playerClan.ClanId, clanMemberId);

        SendToClan(playerClan, new NetworkNotifyBloodFeudSettlementExecutionCancelled(clanMemberId, capturerClanId));
    }

    private bool TryGetPendingSettlementExecution(string playerClanId, Hero hero, out PendingSettlementExecution pendingExecution)
    {
        pendingExecution = null;
        return objectManager.TryGetId(hero, out var heroId) &&
            store.GetPendingSettlementExecutions(playerClanId).TryGetValue(heroId, out pendingExecution);
    }

    private void SendBloodFeuds(BloodFeudPlayerClan playerClan)
    {
        SendToClan(playerClan, new NetworkUpdateBloodFeuds(store.GetBloodFeuds(playerClan.ClanId)));
    }

    private void SendToClan(BloodFeudPlayerClan playerClan, IMessage message)
    {
        foreach (var player in playerClan.Players)
        {
            SendToPlayer(player, message);
        }
    }

    private void SendToPlayer(Player player, IMessage message)
    {
        if (!playerManager.TryGetPeer(player.ControllerId, out var peer)) return;

        network.Send(peer, message);
    }
}
