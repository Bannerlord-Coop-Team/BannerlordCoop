using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEventSides.Patches;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.LandlordNeedsAccessToVillageCommonsIssueBehavior.LandlordNeedsAccessToVillageCommonsIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;

/// <summary>Drives the unstarted server quest and removes its parties when it ends.</summary>
internal interface IVillageCommonsWorldEventService
{
    void HourlyTick();
    void BattleStarted(MapEvent battle);
    void BattleEnded(MapEvent battle);
    void PartyDestroyed(MobileParty party, PartyBase destroyer);
    void End(Quest quest);
}

/// <summary>Tracks the owner's participation across joins, capture and retreat.</summary>
internal class VillageCommonsWorldEventService : IVillageCommonsWorldEventService, IHandler
{
    private readonly IMessageBroker broker;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IVillageCommonsParties parties;
    private readonly IRetreatedMapEventPartyTracker retreats;
    private readonly Dictionary<Quest, MapEvent> ownerBattles = new();
    private readonly Dictionary<MapEvent, List<MobileParty>> pendingRemoval = new();

    public VillageCommonsWorldEventService(IMessageBroker broker, IOutcomeDispatcher dispatcher,
        IVillageCommonsParties parties, IRetreatedMapEventPartyTracker retreats, IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.dispatcher = dispatcher;
        this.parties = parties;
        this.retreats = retreats;
        if (!feature.IsEnabled) return;
        broker.Subscribe<PlayerJoinedBattle>(Joined);
        broker.Subscribe<MapEventFinalized>(Finalized);
        broker.Subscribe<LoadedMapEventsCleaned>(LoadedBattlesRepaired);
    }

    public void Dispose()
    {
        broker.Unsubscribe<PlayerJoinedBattle>(Joined);
        broker.Unsubscribe<MapEventFinalized>(Finalized);
        broker.Unsubscribe<LoadedMapEventsCleaned>(LoadedBattlesRepaired);
        ownerBattles.Clear();
        pendingRemoval.Clear();
    }

    public void HourlyTick()
    {
        List<Quest> withoutParty = null;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (quest.QuestDueTime.IsPast)
            {
                quest.CompleteQuestWithTimeOut();
                return;
            }

            if (MobileParty.MainParty == null)
                (withoutParty ??= new List<Quest>()).Add(quest);
            else
                TickParties(quest);
        });

        // A captive owner's scope clears MainParty. Run the AI encounter in the ordinary campaign context
        // because vanilla reads PartyBase.MainParty on both start and teardown. PartyDestroyed restores the owner.
        if (withoutParty == null) return;
        foreach (var quest in withoutParty)
            GameThread.RunSafe(() => TickParties(quest));
    }

    private void TickParties(Quest quest)
    {
        // Only the staged AI battle may expire after five hours. A player mission owns its own result.
        var rival = quest._rivalMobileParty;
        if (quest._battleStarted)
        {
            if (rival?.MapEvent == null) quest._battleStarted = false;
            else if (!rival.MapEvent.IsInvulnerable || rival.MapEvent.ContainsPlayerParty()) return;
        }

        quest.HourlyTick();
        if (quest.IsOngoing && rival == null && quest._rivalMobileParty != null) parties.Send(quest);
    }

    public void BattleStarted(MapEvent battle)
    {
        // The shared relay already sends coercion to OnMapEventStarted.
        if (battle.IsForcingSupplies || battle.IsForcingVolunteers) return;
        dispatcher.RunAsOwners<Quest>(quest => JoinEscort(quest, battle));
    }

    private void Joined(MessagePayload<PlayerJoinedBattle> payload)
    {
        if (payload.Who is not MapEvent battle) return;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (quest._rivalMobileParty?.MapEvent != battle) return;

            // The server sees the actual join, while the owner's join_encounter menu is local.
            if (quest._battleStarted && battle.IsInvulnerable && battle.ContainsPlayerParty())
                battle.IsInvulnerable = false;

            JoinEscort(quest, battle);
        });
    }

    private void JoinEscort(Quest quest, MapEvent battle)
    {
        var owner = Hero.MainHero.PartyBelongedTo?.Party;
        var rival = quest._rivalMobileParty;
        if (owner?.MapEvent != battle || rival?.MapEvent != battle) return;

        ownerBattles[quest] = battle;
        var herders = quest._herdersMobileParty;
        if (owner.MapEventSide != rival.MapEventSide && herders?.IsActive == true && herders.MapEvent == null)
            MapEventSidePatches.JoinWithPlayer(herders.Party, owner.MapEventSide);
    }

    public void BattleEnded(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (!ownerBattles.TryGetValue(quest, out var joined) || joined != battle) return;

        BattleSideEnum SideOf(MobileParty party) => party?.MapEvent == battle ? party.Party.Side : BattleSideEnum.None;
        var owner = Hero.MainHero.PartyBelongedTo;
        var herders = quest._herdersMobileParty;
        // Vanilla destroys an empty party even on the winning side, after OnMapEventEnded.
        var survived = herders?.IsActive == true && herders.Party.NumberOfAllMembers > 0;
        FinishFight(quest, OwnerWon(SideOf(owner), SideOf(quest._rivalMobileParty),
            survived ? SideOf(herders) : BattleSideEnum.None, battle.WinningSide, retreats.IsRetreated(battle, owner?.Party)));
    });

    internal static bool OwnerWon(BattleSideEnum owner, BattleSideEnum rival, BattleSideEnum herders,
        BattleSideEnum winner, bool retreated) =>
        !retreated && winner != BattleSideEnum.None && owner == winner && herders == winner &&
        rival != BattleSideEnum.None && rival != winner;

    public void PartyDestroyed(MobileParty party, PartyBase destroyer)
    {
        if (!party.IsCurrentlyUsedByAQuest) return;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // DestroyPartyAction calls this before removing the party. Don't destroy it again in OnFinalize.
            if (party == quest._herdersMobileParty)
            {
                quest._herdersMobileParty = null;
                FinishFight(quest, false);
            }
            else if (party == quest._rivalMobileParty)
            {
                quest._rivalMobileParty = null;
                var owner = Hero.MainHero.PartyBelongedTo?.Party;
                FinishFight(quest, destroyer != null && (destroyer == owner || destroyer == quest._herdersMobileParty?.Party));
            }
        });
    }

    private static void FinishFight(Quest quest, bool won)
    {
        if (won)
        {
            quest.AddLog(quest.SuccessWitHWinningTheFightQuestLogText);
            quest.CompleteQuestWithSuccess();
        }
        else
        {
            quest.CompleteQuestWithFail(quest.FailWithLosingTheFightQuestLogText);
        }
    }

    public void End(Quest quest)
    {
        ownerBattles.Remove(quest);
        var herders = quest._herdersMobileParty;
        var rival = quest._rivalMobileParty;
        // Dismissal calls this with the quest still ongoing. Destruction must not trigger another ending.
        quest._herdersMobileParty = null;
        quest._rivalMobileParty = null;
        var battle = rival?.MapEvent;
        if (quest._battleStarted && battle != null && !battle.IsFinalized && battle == herders?.MapEvent &&
            battle.IsInvulnerable && !battle.ContainsPlayerParty())
            battle.FinalizeEvent();

        RemoveWhenFree(herders);
        RemoveWhenFree(rival);
    }

    private void RemoveWhenFree(MobileParty party)
    {
        if (party?.IsActive != true) return;
        var battle = party.MapEvent;
        if (battle == null)
        {
            DestroyPartyAction.Apply(null, party);
            return;
        }

        // OnMapEventEnded runs before the sides detach and destroy defeated parties.
        if (!pendingRemoval.TryGetValue(battle, out var pending))
        {
            pending = new List<MobileParty>();
            pendingRemoval.Add(battle, pending);
        }
        pending.Add(party);
    }

    private void LoadedBattlesRepaired(MessagePayload<LoadedMapEventsCleaned> payload)
    {
        // Startup dismisses quests before repairing player battles. Normal finalization messages are
        // suppressed until the server is running, so collect survivors once the cleaner detaches them.
        foreach (var entry in pendingRemoval.ToArray())
        {
            if (entry.Value.All(party => !party.IsActive || party.MapEvent == null))
                RemoveSurvivors(entry.Key);
        }
    }

    private void Finalized(MessagePayload<MapEventFinalized> payload) => RemoveSurvivors(payload.What.MapEvent);

    private void RemoveSurvivors(MapEvent battle)
    {
        if (!pendingRemoval.TryGetValue(battle, out var pending)) return;
        pendingRemoval.Remove(battle);
        foreach (var party in pending)
        {
            if (!party.IsActive) continue;
            // A defeated player may still be captive in the winning party when it leaves the battle.
            foreach (var troop in party.PrisonRoster.GetTroopRoster().ToList())
            {
                var hero = troop.Character.HeroObject;
                if (hero?.PartyBelongedToAsPrisoner == party.Party) EndCaptivityAction.ApplyByPeace(hero);
            }
            DestroyPartyAction.Apply(null, party);
        }
    }
}
