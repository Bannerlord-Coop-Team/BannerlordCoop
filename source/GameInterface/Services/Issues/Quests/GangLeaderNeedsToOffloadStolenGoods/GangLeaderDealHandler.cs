using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.GameMenus;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// Sends the hideout leader's deal to the server, which checks it like vanilla's dialog, takes the price as the
/// owner and records it before the owner's client applies it.
/// </summary>
internal interface IGangLeaderDealHandler
{
    // Client: the owner picked a deal line in the hideout leader's dialog
    void RequestDeal(Quest quest, GangLeaderDeal deal);
}

internal class GangLeaderDealHandler : IGangLeaderDealHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderDealHandler>();

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueResolver issueResolver;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IIssueConversationGuard conversationGuard;
    private readonly IMenuOptionsRefresher menuRefresher;

    public GangLeaderDealHandler(
        IMessageBroker messageBroker,
        INetwork network,
        IObjectManager objectManager,
        IIssueResolver issueResolver,
        IIssueOwnerResolver ownerResolver,
        IIssueConversationGuard conversationGuard,
        IMenuOptionsRefresher menuRefresher)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.objectManager = objectManager;
        this.issueResolver = issueResolver;
        this.ownerResolver = ownerResolver;
        this.conversationGuard = conversationGuard;
        this.menuRefresher = menuRefresher;

        messageBroker.Subscribe<RequestGangLeaderDeal>(Handle_RequestGangLeaderDeal);
        messageBroker.Subscribe<NetworkGangLeaderDealAccepted>(Handle_NetworkGangLeaderDealAccepted);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<RequestGangLeaderDeal>(Handle_RequestGangLeaderDeal);
        messageBroker.Unsubscribe<NetworkGangLeaderDealAccepted>(Handle_NetworkGangLeaderDealAccepted);
    }

    public void RequestDeal(Quest quest, GangLeaderDeal deal)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId)) return;

        network.SendAll(new RequestGangLeaderDeal(issueOwnerId, issue.StringId, deal));
    }

    private void Handle_RequestGangLeaderDeal(MessagePayload<RequestGangLeaderDeal> payload)
    {
        if (!(payload.Who is NetPeer peer)) return;
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!TryGetQuest(data.IssueOwnerId, data.IssueId, out var quest) || !quest.IsOngoing) return;

            var issue = quest.QuestGiver.Issue;
            if (!ownerResolver.TryResolveRequestingOwner(issue, peer, out var controllerId, out var hero, out var party)) return;

            // What vanilla's hideout leader dialog checks
            var inHideout = party.CurrentSettlement == quest._questHideout;
            // A double click or a stale dialog sends the deal again after it applied
            var alreadyDealt = quest._isPayingForGoods || quest._isFightingForGoods;
            var cantAfford = data.Deal == GangLeaderDeal.Pay && hero.Gold < quest._stolenTradeGoodPrice;
            if (!inHideout || alreadyDealt || cantAfford)
            {
                Logger.Information(
                    "Refused the stolen goods deal of {issue} from {controller}: inHideout={inHideout} alreadyDealt={alreadyDealt} cantAfford={cantAfford}",
                    data.IssueId, controllerId, inHideout, alreadyDealt, cantAfford);
                return;
            }

            using (new MainHeroSubstitutionScope(hero, party))
            {
                if (data.Deal == GangLeaderDeal.Pay) GiveGoldAction.ApplyBetweenCharacters(hero, null, quest._stolenTradeGoodPrice);
                ApplyDeal(quest, data.Deal);
            }

            network.Send(peer, new NetworkGangLeaderDealAccepted(data.IssueOwnerId, data.IssueId, data.Deal));
        }, context: nameof(GangLeaderDealHandler));
    }

    private void Handle_NetworkGangLeaderDealAccepted(MessagePayload<NetworkGangLeaderDealAccepted> payload)
    {
        var data = payload.What;

        GameThread.RunSafe(() => conversationGuard.RunInOrder(() =>
        {
            if (!TryGetQuest(data.IssueOwnerId, data.IssueId, out var quest)) return;

            ApplyDeal(quest, data.Deal);

            // The hideout menu built its options before the reply, so the meeting option would still show
            menuRefresher.RefreshMenuOptions(Campaign.Current.CurrentMenuContext);
        }, data.IssueOwnerId), context: nameof(GangLeaderDealHandler));
    }

    // Vanilla's consequence of the deal lines, the payment is the server's
    private static void ApplyDeal(Quest quest, GangLeaderDeal deal)
    {
        switch (deal)
        {
            case GangLeaderDeal.Pay:
                quest._isPayingForGoods = true;
                quest._playerHasTheGoods = true;
                break;
            case GangLeaderDeal.Fight:
                quest.AddLog(quest.BeforeAttackHideoutQuestLogText);
                quest._isFightingForGoods = true;
                break;
        }
    }

    private bool TryGetQuest(string issueOwnerId, string issueId, out Quest quest)
    {
        quest = null;
        if (!issueResolver.TryResolve(issueOwnerId, issueId, out _, out var issue, out _)) return false;

        quest = issue.IssueQuest as Quest;
        return quest != null;
    }
}
