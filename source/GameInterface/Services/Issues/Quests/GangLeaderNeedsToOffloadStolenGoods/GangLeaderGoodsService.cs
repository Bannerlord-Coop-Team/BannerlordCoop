using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MobileParties.Messages.Behavior;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// Runs the hideout leader's deal and the hideout battle result on the server, so its copy of the quest knows
/// whether the owner paid for the goods and carries them when the merchant hand in arrives.
/// </summary>
internal interface IGangLeaderGoodsService
{
    // Client: the owner picked a deal line in the hideout leader's dialog
    void RequestDeal(Quest quest, bool fight);

    // Server: records an owner whose party joins a hideout battle, at its start or later
    void PartyJoinedBattle(MapEvent mapEvent, PartyBase party);

    // Server: vanilla's OnHideoutBattleCompleted for the owners who fought it
    void HideoutBattleCompleted(BattleSideEnum winnerSide, MapEvent mapEvent);
}

internal class GangLeaderGoodsService : IGangLeaderGoodsService, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderGoodsService>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager playerManager;
    private readonly IOutcomeDispatcher dispatcher;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly Dictionary<MapEvent, HashSet<Quest>> fighters = new();

    public GangLeaderGoodsService(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        IPlayerManager playerManager,
        IOutcomeDispatcher dispatcher,
        IIssueConversationGuard conversationGuard)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.playerManager = playerManager;
        this.dispatcher = dispatcher;
        this.conversationGuard = conversationGuard;

        messageBroker.Subscribe<RequestGangLeaderDeal>(Handle_RequestGangLeaderDeal);
        messageBroker.Subscribe<NetworkGangLeaderDealAccepted>(Handle_NetworkGangLeaderDealAccepted);
        messageBroker.Subscribe<NetworkGangLeaderGoodsTaken>(Handle_NetworkGangLeaderGoodsTaken);
        messageBroker.Subscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Subscribe<EndSettlementEncounterAttempted>(Handle_EndSettlementEncounterAttempted);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestGangLeaderDeal>(Handle_RequestGangLeaderDeal);
        messageBroker.Unsubscribe<NetworkGangLeaderDealAccepted>(Handle_NetworkGangLeaderDealAccepted);
        messageBroker.Unsubscribe<NetworkGangLeaderGoodsTaken>(Handle_NetworkGangLeaderGoodsTaken);
        messageBroker.Unsubscribe<MapEventFinalized>(Handle_MapEventFinalized);
        messageBroker.Unsubscribe<EndSettlementEncounterAttempted>(Handle_EndSettlementEncounterAttempted);
        fighters.Clear();
    }

    public void RequestDeal(Quest quest, bool fight)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId)) return;

        network.SendAll(new RequestGangLeaderDeal(issueOwnerId, issue.StringId, fight));
    }

    // The client's leave goes to the server and comes back as a synced value, so vanilla's OnSettlementLeft never
    // reaches the owner's quest. Run it when the player leaves, while the client still counts as inside, as vanilla does.
    private void Handle_EndSettlementEncounterAttempted(MessagePayload<EndSettlementEncounterAttempted> payload)
    {
        var party = payload.What.Party;
        var settlement = party?.CurrentSettlement ?? Settlement.CurrentSettlement;
        if (party != MobileParty.MainParty || settlement == null) return;

        // Only the owner's client runs its quest, so these are the local player's
        foreach (var quest in Campaign.Current.QuestManager.Quests.OfType<Quest>().Where(quest => quest.IsOngoing).ToList())
            quest.OnSettlementLeft(party, settlement);
    }

    private void Handle_RequestGangLeaderDeal(MessagePayload<RequestGangLeaderDeal> payload)
    {
        if (!(payload.Who is NetPeer peer)) return;
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!TryGetQuest(data.IssueOwnerId, data.IssueId, out var quest) || !quest.IsOngoing ||
                !playerManager.TryGetPlayer(peer, out var player) ||
                !ownerResolver.TryGetOwnerControllerId(quest.QuestGiver.Issue, out var ownerId) || ownerId != player.ControllerId ||
                !objectManager.TryGetObjectWithLogging<Hero>(player.HeroId, out var hero) ||
                !objectManager.TryGetObjectWithLogging<MobileParty>(player.MobilePartyId, out var party)) return;

            // What vanilla's hideout leader dialog checks, a double click or a stale dialog sends it twice
            if (party.CurrentSettlement != quest._questHideout || quest._isPayingForGoods || quest._isFightingForGoods ||
                (!data.Fight && hero.Gold < quest._stolenTradeGoodPrice))
            {
                Logger.Warning("Refused the stolen goods deal of {issue}", data.IssueId);
                return;
            }

            using (new MainHeroSubstitutionScope(hero, party))
            {
                if (!data.Fight) GiveGoldAction.ApplyBetweenCharacters(hero, null, quest._stolenTradeGoodPrice);
                ApplyDeal(quest, data.Fight);
            }

            network.Send(peer, new NetworkGangLeaderDealAccepted(data.IssueOwnerId, data.IssueId, data.Fight));
        }, context: nameof(GangLeaderGoodsService));
    }

    private void Handle_NetworkGangLeaderDealAccepted(MessagePayload<NetworkGangLeaderDealAccepted> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!TryGetQuest(data.IssueOwnerId, data.IssueId, out var quest)) return;

            ApplyDeal(quest, data.Fight);

            // The hideout menu came back before the reply, so its meeting option still shows
            var menu = Campaign.Current.CurrentMenuContext;
            if (menu?.GameMenu.StringId == "hideout_place")
                Campaign.Current.GameMenuManager.RefreshMenuOptionConditions(menu);
        }, data.IssueOwnerId), context: nameof(GangLeaderGoodsService));
    }

    // Vanilla's consequence of the deal lines, the payment is the server's
    private static void ApplyDeal(Quest quest, bool fight)
    {
        if (fight)
        {
            quest.AddLog(quest.BeforeAttackHideoutQuestLogText);
            quest._isFightingForGoods = true;
            return;
        }

        quest._isPayingForGoods = true;
        quest._playerHasTheGoods = true;
    }

    public void PartyJoinedBattle(MapEvent mapEvent, PartyBase party)
    {
        if (!mapEvent.IsHideoutBattle) return;

        dispatcher.RunAsOwners<Quest>(quest =>
        {
            // MainParty keeps the caller's party for an owner without one, so compare the owner's own party
            if (Hero.MainHero.PartyBelongedTo?.Party != party) return;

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

            // Vanilla reads the player's side now, so an owner who left or whose defeat removed the party fails
            var party = Hero.MainHero.PartyBelongedTo?.Party;
            var side = party != null && party.MapEvent == mapEvent ? party.Side : BattleSideEnum.None;
            if (side != winnerSide)
            {
                quest.FailQuestByLosingHideoutBattle();
                return;
            }

            if (mapEvent.MapEventSettlement != quest._questHideout || quest._playerHasTheGoods) return;

            quest._playerHasTheGoods = true;
            SendGoodsTaken(quest);
        });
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
        }, data.IssueOwnerId), context: nameof(GangLeaderGoodsService));
    }

    private bool TryGetQuest(string issueOwnerId, string issueId, out Quest quest)
    {
        quest = null;
        if (!issueResolver.TryResolve(issueOwnerId, issueId, out _, out var issue, out _)) return false;

        quest = issue.IssueQuest as Quest;
        return quest != null;
    }
}
