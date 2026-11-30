using Common;
using Common.Messaging;
using Common.Util;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Players.Messages;
using Moq;
using System;
using TaleWorlds.CampaignSystem.Issues;
using Xunit;
using Issue = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsToOffloadStolenGoodsIssueBehavior.GangLeaderNeedsToOffloadStolenGoodsIssue;

namespace GameInterface.Tests.Services.Issues;

/// <summary>Checks which issues the sweep ends when a player is removed, without a campaign.</summary>
[Collection(ModInformationRoleCollection.Name)]
public class ActiveIssueDismisserTests
{
    private readonly Mock<IIssueOwnerResolver> owners = new();
    private readonly Mock<IPlayerManager> players = new();

    [Fact]
    public void PlayerRemovedEndsOnlyTheRemovedPlayersIssues()
    {
        var removedTroops = IssueOf("removed", IssueBase.IssueState.SolvingWithAlternativeSolution);
        var removedQuest = IssueOf("removed", IssueBase.IssueState.SolvingWithQuestSolution);
        var otherQuest = IssueOf("other", IssueBase.IssueState.SolvingWithQuestSolution);
        // Game over keeps the removed player connected, so only the owner match ends its issues
        Connected("removed");
        Connected("other");
        var issues = new Mock<IIssueResolver>();
        issues.Setup(value => value.RegisteredIssues()).Returns(new IssueBase[] { removedTroops, removedQuest, otherQuest });
        var endings = new Mock<IIssueEndingCoordinator>();
        var broker = new Mock<IMessageBroker>();
        Action<MessagePayload<PlayerRemoved>> handle = null!;
        broker.Setup(value => value.Subscribe(It.IsAny<Action<MessagePayload<PlayerRemoved>>>()))
            .Callback<Action<MessagePayload<PlayerRemoved>>>(handler => handle = handler);

        var wasServer = ModInformation.IsServer;
        ModInformation.IsServer = true;
        try
        {
            using var sweep = new ActiveIssueDismisser(broker.Object, issues.Object, owners.Object, players.Object, endings.Object);
            handle(new MessagePayload<PlayerRemoved>(this, new PlayerRemoved("removed")));
            GameThread.Run(() => { }, blocking: true);
        }
        finally
        {
            ModInformation.IsServer = wasServer;
        }

        endings.Verify(value => value.EndWithoutOwner(removedTroops, IssueOutcome.AlternativeSolution), Times.Once);
        endings.Verify(value => value.EndWithoutOwner(removedQuest, IssueOutcome.QuestCancel), Times.Once);
        endings.Verify(value => value.EndWithoutOwner(otherQuest, It.IsAny<IssueOutcome>()), Times.Never);
    }

    private Issue IssueOf(string controllerId, IssueBase.IssueState state)
    {
        var issue = ObjectHelper.SkipConstructor<Issue>();
        issue._issueState = state;
        owners.Setup(value => value.TryGetOwnerControllerId(issue, out controllerId)).Returns(true);
        return issue;
    }

    private void Connected(string controllerId)
    {
        var player = new Player(controllerId, controllerId + "_hero", controllerId + "_party", "clan", "character");
        players.Setup(value => value.TryGetPlayer(controllerId, out player)).Returns(true);
        players.Setup(value => value.IsConnected(player)).Returns(true);
    }
}
