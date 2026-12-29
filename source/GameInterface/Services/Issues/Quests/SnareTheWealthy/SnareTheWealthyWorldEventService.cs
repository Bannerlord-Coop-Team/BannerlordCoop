using Coop.Api.Messaging;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Drives the server's unstarted escort quest and removes its temporary parties.</summary>
internal interface ISnareTheWealthyWorldEventService
{
    void HourlyTick();
    void SettlementLeft(MobileParty party, Settlement settlement);
    void VillageChanged(Village village, Village.VillageStates previous, Village.VillageStates current, MobileParty raider);
    void JoinedArmy(MobileParty party);
    void CanBecomePrisoner(Hero hero, ref bool result);
    void TrackParties(Quest quest);
    void End(Quest quest);
}

/// <inheritdoc/>
internal class SnareTheWealthyWorldEventService : ISnareTheWealthyWorldEventService, IHandler
{
    private readonly IMessageBroker broker;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly ISnareTheWealthyBattleService battles;
    private readonly QuestPartyCleanup cleanup;

    public SnareTheWealthyWorldEventService(IMessageBroker broker, IOutcomeDispatcher dispatcher,
        ISnareTheWealthyBattleService battles, QuestPartyCleanup cleanup, IQuestFeatureFlag feature)
    {
        this.broker = broker;
        this.dispatcher = dispatcher;
        this.battles = battles;
        this.cleanup = cleanup;
        if (!feature.IsEnabled) broker.Subscribe<QuestBeingPurged>(Purging);
    }

    public void Dispose()
    {
        broker.Unsubscribe<QuestBeingPurged>(Purging);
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
        // The caravan waits while the owner is captive or away from the registered party.
        var ownerInRegisteredParty = owner != null && owner == MobileParty.MainParty;
        if (!ownerInRegisteredParty)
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

    public void TrackParties(Quest quest)
    {
        cleanup.Track(quest._caravanParty);
        cleanup.Track(quest._gangParty);
    }

    public void End(Quest quest)
    {
        battles.Forget(quest);
        var caravan = quest._caravanParty;
        var gang = quest._gangParty;
        quest._caravanParty = null;
        quest._gangParty = null;

        // Keep the battle factions until detach. MobileParty.OnRemoveParty clears ActualClan.
        cleanup.RemoveWhenFree(caravan);
        cleanup.RemoveWhenFree(gang);
    }

    private void Purging(MessagePayload<QuestBeingPurged> payload)
    {
        if (payload.What.Quest is Quest quest) End(quest);
    }
}
