using Common;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// Runs vanilla's hideout battle result for the stolen goods quest on the server, where the quest's own listener
/// never fires, for the owners whose party fought the battle.
/// </summary>
internal interface IGangLeaderHideoutBattleService
{
    // Server: vanilla's OnHideoutBattleCompleted for the owners who fought it
    void HideoutBattleCompleted(BattleSideEnum winnerSide, MapEvent mapEvent);
}

internal class GangLeaderHideoutBattleService : IGangLeaderHideoutBattleService, IHandler
{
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

    // Published when a player party joins a battle, at its start or later
    private void Handle_MapEventInvolvedPartiesAdded(MessagePayload<MapEventInvolvedPartiesAdded> payload)
    {
        var mapEvent = payload.What.MapEvent;
        if (!mapEvent.IsHideoutBattle) return;

        var parties = payload.What.AddedParties.Select(entry => entry.Party).ToList();
        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // MainParty keeps the caller's party for an owner without one, so look for the owner's own party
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

            var outcome = Classify(OwnerSide(mapEvent), winnerSide,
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

    // Vanilla's OnHideoutBattleCompleted: losing any hideout battle fails the quest, winning at its hideout gives the goods
    internal static GangLeaderHideoutBattleOutcome Classify(BattleSideEnum ownerSide, BattleSideEnum winnerSide,
        bool atQuestHideout, bool hasGoods)
    {
        if (ownerSide != winnerSide) return GangLeaderHideoutBattleOutcome.Lost;
        if (!atQuestHideout || hasGoods) return GangLeaderHideoutBattleOutcome.None;
        return GangLeaderHideoutBattleOutcome.GoodsTaken;
    }

    // Run as the owner. A defeated party is already out of the battle and a retreated one stays on its side until the
    // event is finalized, so both are on no side, which vanilla fails.
    private BattleSideEnum OwnerSide(MapEvent mapEvent)
    {
        var party = Hero.MainHero.PartyBelongedTo?.Party;
        var side = BattleSideEnum.None;
        if (party?.MapEvent == mapEvent && !retreatedPartyTracker.IsRetreated(mapEvent, party)) side = party.Side;
        return side;
    }

    private void Handle_MapEventFinalized(MessagePayload<MapEventFinalized> payload) => fighters.Remove(payload.What.MapEvent);

    private void SendGoodsTaken(Quest quest)
    {
        var issue = quest.QuestGiver.Issue;
        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId) ||
            !ownerResolver.TryGetOwnerControllerId(issue, out var controllerId) ||
            !playerManager.TryGetPeer(controllerId, out var peer)) return;

        network.Send(peer, new NetworkGangLeaderGoodsTaken(issueOwnerId, issue.StringId));
    }

    private void Handle_NetworkGangLeaderGoodsTaken(MessagePayload<NetworkGangLeaderGoodsTaken> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (TryGetQuest(data.IssueOwnerId, data.IssueId, out var quest)) quest._playerHasTheGoods = true;
        }, data.IssueOwnerId), context: nameof(GangLeaderHideoutBattleService));
    }

    private bool TryGetQuest(string issueOwnerId, string issueId, out Quest quest)
    {
        quest = null;
        if (!issueResolver.TryResolve(issueOwnerId, issueId, out _, out var issue, out _)) return false;

        quest = issue.IssueQuest as Quest;
        return quest != null;
    }
}
