using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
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
        broker.Subscribe<MapEventInvolvedPartiesAdded>(Joined);
        broker.Subscribe<MapEventFinalized>(Finalized);
    }

    public void Dispose()
    {
        broker.Unsubscribe<MapEventInvolvedPartiesAdded>(Joined);
        broker.Unsubscribe<MapEventFinalized>(Finalized);
        ownerBattles.Clear();
        pendingRemoval.Clear();
    }

    public void HourlyTick() => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (quest.QuestDueTime.IsPast)
        {
            quest.CompleteQuestWithTimeOut();
            return;
        }

        // Only the staged AI battle may expire after five hours. A player mission owns its own result.
        var rival = quest._rivalMobileParty;
        if (quest._battleStarted)
        {
            if (rival?.MapEvent == null) quest._battleStarted = false;
            else if (!rival.MapEvent.IsInvulnerable || rival.MapEvent.ContainsPlayerParty()) return;
        }

        quest.HourlyTick();
        if (quest.IsOngoing && rival == null && quest._rivalMobileParty != null) parties.Send(quest);
    });

    public void BattleStarted(MapEvent battle)
    {
        // The shared relay already sends coercion to OnMapEventStarted.
        if (battle.IsForcingSupplies || battle.IsForcingVolunteers) return;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            var owner = Hero.MainHero.PartyBelongedTo;
            if (owner?.MapEvent != battle || quest._rivalMobileParty?.MapEvent != battle) return;

            ownerBattles[quest] = battle;
            if (quest._herdersMobileParty?.IsActive == true && quest._herdersMobileParty.MapEvent == null)
                quest._herdersMobileParty.Party.MapEventSide = owner.Party.MapEventSide;
        });
    }

    private void Joined(MessagePayload<MapEventInvolvedPartiesAdded> payload)
    {
        var battle = payload.What.MapEvent;
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (quest._rivalMobileParty?.MapEvent != battle) return;

            // The server sees the actual join, while the owner's join_encounter menu is local.
            if (quest._battleStarted && battle.IsInvulnerable && battle.ContainsPlayerParty())
                battle.IsInvulnerable = false;

            var owner = Hero.MainHero.PartyBelongedTo?.Party;
            if (owner != null && payload.What.AddedParties.Any(entry => entry.Party == owner))
                ownerBattles[quest] = battle;
        });
    }

    public void BattleEnded(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (!ownerBattles.TryGetValue(quest, out var joined) || joined != battle) return;
        var owner = Hero.MainHero.PartyBelongedTo?.Party;
        var side = owner?.MapEvent == battle ? owner.Side : BattleSideEnum.None;
        FinishFight(quest, OwnerWon(side, battle.WinningSide, retreats.IsRetreated(battle, owner)));
    });

    internal static bool OwnerWon(BattleSideEnum ownerSide, BattleSideEnum winner, bool retreated) =>
        !retreated && ownerSide != BattleSideEnum.None && ownerSide == winner;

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

    private void Finalized(MessagePayload<MapEventFinalized> payload)
    {
        var battle = payload.What.MapEvent;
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
