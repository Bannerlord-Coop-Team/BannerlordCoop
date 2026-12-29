using Common;
using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Drives the server's unstarted quest, including joins and cleanup after a saved battle.</summary>
internal class SnareTheWealthyWorldEventHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly SnareTheWealthyFinalizationProofStrategy outcomes;
    private readonly IMapEventInitializationBarrier initialization;
    private readonly Dictionary<MobileParty, SnareTheWealthyBattleSetup> pendingBattles = new();
    private readonly HashSet<(Quest Quest, MapEvent Battle)> ownerBattles = new();
    private List<MobileParty> pendingRemoval = new();

    public SnareTheWealthyWorldEventHandler(IMessageBroker broker, IOutcomeDispatcher dispatcher,
        SnareTheWealthyFinalizationProofStrategy outcomes, IMapEventInitializationBarrier initialization,
        IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.dispatcher = dispatcher;
        this.outcomes = outcomes;
        this.initialization = initialization;
        if (!feature.IsEnabled) return;
        broker.Subscribe<PlayerJoinedBattle>(Joined);
        broker.Subscribe<MapEventFinalized>(Finalized);
        broker.Subscribe<LoadedMapEventsCleaned>(Loaded);
    }

    public void Dispose()
    {
        broker.Unsubscribe<PlayerJoinedBattle>(Joined);
        broker.Unsubscribe<MapEventFinalized>(Finalized);
        broker.Unsubscribe<LoadedMapEventsCleaned>(Loaded);
        pendingBattles.Clear();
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

        var owner = Hero.MainHero.PartyBelongedTo;
        var caravan = quest._caravanParty;
        if (caravan?.IsActive != true || caravan.MapEvent != null || ConversationPartyHold.IsInPlayerConversation(caravan))
            return;

        // A conversation can release the AI lock and clear the escort order.
        if (!caravan.Ai.DoNotMakeNewDecisions) caravan.Ai.SetDoNotMakeNewDecisions(true);
        if (owner == null || owner != MobileParty.MainParty)
        {
            if (caravan.DefaultBehavior != AiBehavior.Hold) caravan.SetMoveModeHold();
            quest._isCaravanFollowing = false;
            return;
        }
        quest.HourlyTick();
    });

    public void SettlementLeft(MobileParty party, Settlement settlement) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (party != null && party == Hero.MainHero.PartyBelongedTo && quest._caravanParty?.MapEvent == null)
            quest.OnSettlementLeft(party, settlement);
    });

    public void VillageChanged(Village village, Village.VillageStates previous, Village.VillageStates current, MobileParty raider) =>
        dispatcher.RunAsOwners<Quest>(quest => quest.OnVillageStateChanged(village, previous, current, raider));

    public void JoinedArmy(MobileParty party) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        if (party != null && party == Hero.MainHero.PartyBelongedTo) quest.OnPartyJoinedArmy(party);
    });

    public void CanBecomePrisoner(Hero hero, ref bool result)
    {
        var allowed = result;
        dispatcher.RunAsOwner<Quest>(hero, quest => quest.CanHeroBecomePrisoner(hero, ref allowed));
        result = allowed;
    }

    public void PrepareBattle(Quest quest, Hero hero, MobileParty owner, SnareTheWealthyAction action)
    {
        var choice = action switch
        {
            SnareTheWealthyAction.SideWithGang => Choice.SidedWithGang,
            SnareTheWealthyAction.SideWithCaravan => Choice.SidedWithCaravan,
            SnareTheWealthyAction.BetrayBoth => Choice.BetrayedBoth,
            _ => Choice.None,
        };
        if (choice == Choice.None) return;
        var setup = new SnareTheWealthyBattleSetup(quest, hero, owner, choice);
        pendingBattles.Remove(quest._caravanParty);
        pendingBattles.Remove(quest._gangParty);
        pendingBattles[setup.Attacker] = setup;
    }

    public bool BeginBattle(PartyBase attacker, PartyBase defender, out SnareTheWealthyBattleSetup setup)
    {
        setup = null;
        var party = attacker?.MobileParty;
        if (party == null || !pendingBattles.TryGetValue(party, out var pending) || pending.Defender != defender)
            return true;
        pendingBattles.Remove(party);
        setup = pending;
        return setup.Begin();
    }

    public bool FinishBattleCreation(SnareTheWealthyBattleSetup setup, MapEvent battle)
    {
        // Registration can abort after OnMapEventStarted and return the detached event.
        if (battle != null && setup.Attacker.MapEvent == battle && setup.Defender.MapEvent == battle &&
            initialization.IsCommitted(battle)) return true;

        ownerBattles.RemoveWhere(entry => entry.Quest == setup.Escort &&
            (entry.Battle == battle || !initialization.IsCommitted(entry.Battle)));
        setup.RollBack();
        return false;
    }

    public void BattleStarted(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        var owner = Hero.MainHero.PartyBelongedTo;
        if (quest._caravanParty == null || owner?.MapEvent != battle) return;
        ownerBattles.Add((quest, battle));
        SnareTheWealthyBattleSetup.JoinThirdParty(quest, battle, owner);
    });

    private void Joined(MessagePayload<PlayerJoinedBattle> payload)
    {
        if (payload.Who is MapEvent battle) BattleStarted(battle);
    }

    public void BattleEnded(MapEvent battle) => dispatcher.RunAsOwners<Quest>(quest =>
    {
        // A retreat can free the owner to start a second encounter before the first ends.
        var joined = ownerBattles.Remove((quest, battle));
        outcomes.BattleEnded(quest, battle, joined);
    });

    public void End(Quest quest)
    {
        ownerBattles.RemoveWhere(entry => entry.Quest == quest);
        RemoveWhenFree(quest._caravanParty);
        RemoveWhenFree(quest._gangParty);
        quest._caravanParty = null;
        quest._gangParty = null;
    }

    private void RemoveWhenFree(MobileParty party)
    {
        if (party == null) return;
        pendingBattles.Remove(party);
        if (!party.IsActive) return;
        if (party.MapEvent == null) DestroyPartyAction.Apply(null, party);
        else if (!pendingRemoval.Contains(party)) pendingRemoval.Add(party);
    }

    public void SyncData(IDataStore dataStore)
    {
        // A disconnect can dismiss the issue before a save, leaving no quest to find these parties through.
        dataStore.SyncData("coop_snare_pending_removal", ref pendingRemoval);
        pendingRemoval ??= new List<MobileParty>();
    }

    private void Loaded(MessagePayload<LoadedMapEventsCleaned> payload) => RemoveSurvivors();

    private void Finalized(MessagePayload<MapEventFinalized> payload)
    {
        // The party that triggered finalization can still be inside its MapEventSide setter.
        if (pendingRemoval.Count > 0) GameThread.EnqueueSafe(RemoveSurvivors, context: nameof(RemoveSurvivors));
    }

    private void RemoveSurvivors()
    {
        foreach (var party in pendingRemoval.ToArray())
        {
            if (party?.IsActive == true && party.MapEvent != null) continue;
            pendingRemoval.Remove(party);
            if (party?.IsActive != true) continue;
            foreach (var troop in party.PrisonRoster.GetTroopRoster().ToList())
            {
                var hero = troop.Character.HeroObject;
                if (hero?.PartyBelongedToAsPrisoner == party.Party) EndCaptivityAction.ApplyByPeace(hero);
            }
            DestroyPartyAction.Apply(null, party);
        }
    }
}
