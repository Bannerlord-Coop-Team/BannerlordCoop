using Common;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using LiteNetLib;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordTheArtOfTheTradeIssueBehavior.LandLordTheArtOfTheTradeIssueQuest;

namespace GameInterface.Services.Issues.Quests.ArtOfTrade;

/// <summary>The owner is about to send a choice that the server settles with the sale totals.</summary>
public readonly struct ArtOfTradeProgressChanged : IEvent
{
    public readonly Quest Quest;

    public ArtOfTradeProgressChanged(Quest quest) => Quest = quest;
}

/// <summary>Sales only run on the owner's client, so its totals are copied to the server's quest before each choice.</summary>
internal class ArtOfTradeProgressHandler : IHandler
{
    private readonly IMessageBroker broker;
    private readonly INetwork network;
    private readonly IObjectManager objects;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnershipRegistry ownership;
    private readonly IPlayerManager players;

    public ArtOfTradeProgressHandler(IMessageBroker broker, INetwork network, IObjectManager objects,
        IIssueResolver issues, IIssueOwnershipRegistry ownership, IPlayerManager players)
    {
        this.broker = broker;
        this.network = network;
        this.objects = objects;
        this.issues = issues;
        this.ownership = ownership;
        this.players = players;
        broker.Subscribe<ArtOfTradeProgressChanged>(Send);
        broker.Subscribe<RequestArtOfTradeProgress>(Receive);
    }

    public void Dispose()
    {
        broker.Unsubscribe<ArtOfTradeProgressChanged>(Send);
        broker.Unsubscribe<RequestArtOfTradeProgress>(Receive);
    }

    private void Send(MessagePayload<ArtOfTradeProgressChanged> payload)
    {
        var quest = payload.What.Quest;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetIdWithLogging(quest.QuestGiver, out var giverId)) return;
        network.SendAll(new RequestArtOfTradeProgress(giverId, issue.StringId, quest._soldCount, quest._gatheredDenars, quest._daysPassed));
    }

    private void Receive(MessagePayload<RequestArtOfTradeProgress> payload)
    {
        if (!(payload.Who is NetPeer peer) || !players.TryGetPlayer(peer, out var player)) return;
        var data = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!ownership.TryGetOwner(data.IssueOwnerId, data.IssueId, out var owner) || owner != player.ControllerId ||
                !issues.TryResolve(data.IssueOwnerId, data.IssueId, out _, out var issue, out _) ||
                !(issue.IssueQuest is Quest quest) || quest._soldItemAmountLog == null) return;

            quest._soldCount = data.SoldCount;
            quest._gatheredDenars = data.GatheredDenars;
            quest._daysPassed = data.DaysPassed;
            quest._productsUndersold = quest._gatheredDenars < quest._targetDenarsToAchieve;
        }, context: nameof(ArtOfTradeProgressHandler));
    }
}
