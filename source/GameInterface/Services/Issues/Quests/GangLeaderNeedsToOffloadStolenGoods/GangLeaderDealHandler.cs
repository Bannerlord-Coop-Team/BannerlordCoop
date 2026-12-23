using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.GameMenus;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using LiteNetLib;
using Serilog;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;

/// <summary>
/// Routes the hideout leader's deal lines through the server. The server checks and applies the owner's choice,
/// then replies so the owner's client can apply it.
/// </summary>
internal interface IGangLeaderDealHandler
{
    void RewireDealLines(Quest quest, DialogFlow flow);
}

internal class GangLeaderDealHandler : IGangLeaderDealHandler, IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangLeaderDealHandler>();

    // Vanilla's text ids of the hideout leader's answers to paying and to refusing to pay
    internal static readonly IReadOnlyDictionary<string, GangLeaderDeal> DealLines =
        new ReadOnlyDictionary<string, GangLeaderDeal>(new Dictionary<string, GangLeaderDeal>
        {
            ["21Y4tWE9"] = GangLeaderDeal.Pay,
            ["M8j6J8aN"] = GangLeaderDeal.Fight,
        });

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

    public void RewireDealLines(Quest quest, DialogFlow flow)
    {
        var found = new HashSet<string>();
        foreach (var line in flow.Lines)
        {
            var id = line.Text?.GetID();
            if (id == null || !DealLines.TryGetValue(id, out var deal)) continue;

            line.ConsequenceDelegate = () => RequestDeal(quest, deal);
            found.Add(id);
        }

        if (found.Count != DealLines.Count)
            Logger.Error("Found {count} of {expected} hideout leader deal lines for {quest}, the rest stay on this client",
                found.Count, DealLines.Count, quest.StringId);
    }

    private void RequestDeal(Quest quest, GangLeaderDeal deal)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null)
        {
            Logger.Warning("Found no issue for {quest}, the hideout leader deal was not sent", quest.StringId);
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId)) return;

        network.SendAll(new RequestGangLeaderDeal(issueOwnerId, issue.StringId, deal));
    }

    private void Handle_RequestGangLeaderDeal(MessagePayload<RequestGangLeaderDeal> payload)
    {
        if (!(payload.Who is NetPeer peer)) return;
        var data = payload.What;

        GameThread.RunSafe(() =>
        {
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _)) return;

            if (!(issue.IssueQuest is Quest quest) || !quest.IsOngoing)
            {
                Logger.Information("Refused the stolen goods deal of {issue} because the quest is no longer active", data.IssueId);
                return;
            }

            if (!ownerResolver.TryResolveRequestingOwner(issue, peer, out var controllerId, out var hero, out var party)) return;

            // What vanilla's hideout leader dialog checks
            var inHideout = party.CurrentSettlement == quest._questHideout;
            var cantAfford = data.Deal == GangLeaderDeal.Pay && hero.Gold < quest._stolenTradeGoodPrice;
            // A double click or a stale dialog sends the deal again after it applied
            var alreadyDealt = quest._isPayingForGoods || quest._isFightingForGoods;
            if (!inHideout || cantAfford || alreadyDealt)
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
            if (!issueResolver.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _)) return;
            if (!(issue.IssueQuest is Quest quest))
            {
                Logger.Warning("Found no stolen goods quest for {issue}, skipping the accepted hideout deal", data.IssueId);
                return;
            }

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
}
