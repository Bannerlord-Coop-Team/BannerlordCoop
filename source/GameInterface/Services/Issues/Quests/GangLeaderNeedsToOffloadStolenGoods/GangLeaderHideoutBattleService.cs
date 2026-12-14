using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// Records attacks on the quest's hideout and applies battle results for owners who fought on the server.
/// Delivers the goods to the owner's client after a win at the quest hideout.
/// </summary>
internal interface IGangLeaderHideoutBattleService
{
    // Server: vanilla's OnHideoutBattleCompleted for the owners who fought it
    void HideoutBattleCompleted(BattleSideEnum winnerSide, MapEvent mapEvent);
}

/// <inheritdoc/>
internal class GangLeaderHideoutBattleService : IGangLeaderHideoutBattleService, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderHideoutBattleService>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager playerManager;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly IRetreatedMapEventPartyTracker retreatedPartyTracker;

    // The quests whose owner joined each hideout battle, recorded at join because a defeat removes the party before
    // the battle completes
    private readonly Dictionary<MapEvent, HashSet<Quest>> fighters = new();

    public GangLeaderHideoutBattleService(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        IPlayerManager playerManager,
        IOutcomeDispatcher dispatcher,
        IIssueConversationGuard conversationGuard,
        IRetreatedMapEventPartyTracker retreatedPartyTracker)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.playerManager = playerManager;
        this.dispatcher = dispatcher;
        this.conversationGuard = conversationGuard;
        this.retreatedPartyTracker = retreatedPartyTracker;

        messageBroker.Subscribe<MapEventInvolvedPartiesAdded>(Handle_MapEventInvolvedPartiesAdded);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Subscribe<NetworkGangLeaderGoodsTaken>(Handle_NetworkGangLeaderGoodsTaken);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<MapEventInvolvedPartiesAdded>(Handle_MapEventInvolvedPartiesAdded);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Unsubscribe<NetworkGangLeaderGoodsTaken>(Handle_NetworkGangLeaderGoodsTaken);
        fighters.Clear();
    }

    // Records owners who join at any point and marks attacks on their quest hideout as fights for the goods.
    private void Handle_MapEventInvolvedPartiesAdded(MessagePayload<MapEventInvolvedPartiesAdded> payload)
    {
        var mapEvent = payload.What.MapEvent;
        if (!mapEvent.IsHideoutBattle) return;

        var parties = payload.What.AddedParties.Select(entry => entry.Party).ToList();
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // MainParty can be a registered party the owner has left, or the caller's party if none resolves.
            var party = Hero.MainHero.PartyBelongedTo?.Party;
            if (party == null || !parties.Contains(party)) return;

            if (!fighters.TryGetValue(mapEvent, out var quests))
            {
                quests = new HashSet<Quest>();
                fighters.Add(mapEvent, quests);
            }
            quests.Add(quest);

            // Vanilla's OnMapEventStarted, attacking the quest's hideout takes the goods by force
            if (mapEvent.MapEventSettlement == quest._questHideout && party.Side == BattleSideEnum.Attacker)
                quest._isFightingForGoods = true;
        });
    }

    public void HideoutBattleCompleted(BattleSideEnum winnerSide, MapEvent mapEvent)
    {
        if (!fighters.TryGetValue(mapEvent, out var quests)) return;
        fighters.Remove(mapEvent);

        dispatcher.RunAsOwners<Quest>(quest =>
        {
            if (!quests.Contains(quest)) return;

            var party = Hero.MainHero.PartyBelongedTo?.Party;
            var outcome = Classify(OwnerSide(mapEvent, party), winnerSide,
                atQuestHideout: mapEvent.MapEventSettlement == quest._questHideout,
                hasGoods: quest._playerHasTheGoods);

            switch (outcome)
            {
                case GangLeaderHideoutBattleOutcome.Lost:
                    quest.FailQuestByLosingHideoutBattle();
                    break;
                case GangLeaderHideoutBattleOutcome.GoodsTaken:
                    quest._playerHasTheGoods = true;
                    SendGoodsTaken(quest);
                    break;
            }
        });
    }

    // Failed-finalization recovery clears entries left when OnMapEventEnded throws before the hideout callback.
    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload) => fighters.Remove(payload.What.MapEvent);

    // Vanilla's OnHideoutBattleCompleted: losing any hideout battle fails the quest, winning at its hideout gives the goods
    internal static GangLeaderHideoutBattleOutcome Classify(BattleSideEnum ownerSide, BattleSideEnum winnerSide,
        bool atQuestHideout, bool hasGoods)
    {
        if (ownerSide != winnerSide) return GangLeaderHideoutBattleOutcome.Lost;
        if (!atQuestHideout || hasGoods) return GangLeaderHideoutBattleOutcome.None;
        return GangLeaderHideoutBattleOutcome.GoodsTaken;
    }

    // A retreated party keeps its side until finalization but counts as out of the battle.
    private BattleSideEnum OwnerSide(MapEvent mapEvent, PartyBase party)
    {
        if (party?.MapEvent != mapEvent || retreatedPartyTracker.IsRetreated(mapEvent, party)) return BattleSideEnum.None;
        return party.Side;
    }

    private void SendGoodsTaken(Quest quest)
    {
        var issue = quest.QuestGiver.Issue;
        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId)) return;
        if (!ownerResolver.TryGetOwnerControllerId(issue, out var controllerId))
        {
            Logger.Warning("Found no owner for {issue}, the stolen goods update was not sent", issue.StringId);
            return;
        }

        if (!playerManager.TryGetPeer(controllerId, out var peer)) return;

        network.Send(peer, new NetworkGangLeaderGoodsTaken(issueOwnerId, issue.StringId));
    }

    private void Handle_NetworkGangLeaderGoodsTaken(MessagePayload<NetworkGangLeaderGoodsTaken> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _)) return;
            if (!(issue.IssueQuest is Quest quest))
            {
                Logger.Warning("Found no stolen goods quest for {issue}, skipping the stolen goods update", data.IssueId);
                return;
            }

            quest._playerHasTheGoods = true;
        }, data.IssueOwnerId), context: nameof(GangLeaderHideoutBattleService));
    }
}
