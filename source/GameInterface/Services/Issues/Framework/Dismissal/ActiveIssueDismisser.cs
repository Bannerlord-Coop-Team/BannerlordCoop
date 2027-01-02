using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network.Messages;
using GameInterface.Registry.Messages;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Messages;
using Serilog;
using System;
using TaleWorlds.CampaignSystem.Issues;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>
/// Ends every registered issue being solved whose player is gone, swept at server start, on a disconnect and on a removal.
/// </summary>
internal class ActiveIssueDismisser : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<ActiveIssueDismisser>();

    private readonly IMessageBroker messageBroker;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager playerManager;
    private readonly IIssueEndingCoordinator endings;

    public ActiveIssueDismisser(
        IMessageBroker messageBroker,
        IIssueResolver issues,
        IIssueOwnerResolver ownerResolver,
        IPlayerManager playerManager,
        IIssueEndingCoordinator endings)
    {
        this.messageBroker = messageBroker;
        this.issues = issues;
        this.ownerResolver = ownerResolver;
        this.playerManager = playerManager;
        this.endings = endings;

        messageBroker.Subscribe<AllGameObjectsRegistered>(Handle_AllGameObjectsRegistered);
        messageBroker.Subscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Subscribe<PlayerRegistrationRemoved>(Handle_PlayerRegistrationRemoved);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<AllGameObjectsRegistered>(Handle_AllGameObjectsRegistered);
        messageBroker.Unsubscribe<PlayerDisconnected>(Handle_PlayerDisconnected);
        messageBroker.Unsubscribe<PlayerRegistrationRemoved>(Handle_PlayerRegistrationRemoved);
    }

    private void Handle_AllGameObjectsRegistered(MessagePayload<AllGameObjectsRegistered> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        try
        {
            EndIssuesWhere(IsOfAGonePlayer, atStartup: true);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Dismissing the active issues failed");
        }
    }

    private void Handle_PlayerDisconnected(MessagePayload<PlayerDisconnected> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        GameThread.RunSafe(() => EndIssuesWhere(IsOfAGonePlayer), context: nameof(ActiveIssueDismisser));
    }

    // Owner entries point at a controller, so the removed player's issues would otherwise come back to the controller's next character.
    // Troops whose accept threw lost their owner entry, so the sweep also ends every issue of a gone player.
    private void Handle_PlayerRegistrationRemoved(MessagePayload<PlayerRegistrationRemoved> payload)
    {
        if (ModInformation.IsClient)
        {
            return;
        }

        var controllerId = payload.What.ControllerId;
        GameThread.RunSafe(() => EndIssuesWhere(issue => IsOwnedBy(issue, controllerId) || IsOfAGonePlayer(issue)),
            context: nameof(ActiveIssueDismisser));
    }

    private void EndIssuesWhere(Func<IssueBase, bool> playerIsGone, bool atStartup = false)
    {
        var dismissed = 0;
        foreach (var issue in issues.RegisteredIssues())
        {
            var beingSolved = issue.IsSolvingWithQuest || issue.IsSolvingWithLordSolution || issue.IsSolvingWithAlternative;
            if (!beingSolved || !playerIsGone(issue)) continue;

            var outcome = issue.IsSolvingWithAlternative ? IssueOutcome.AlternativeSolution : IssueOutcome.QuestCancel;
            endings.EndWithoutOwner(issue, outcome, atStartup);
            dismissed++;
        }

        if (dismissed > 0)
        {
            Logger.Information("Dismissed {count} active issues, quests do not outlive their player or the server", dismissed);
        }
    }

    // A quest ends once its player is offline, sent troops only once nobody owns them any more
    private bool IsOfAGonePlayer(IssueBase issue)
    {
        if (issue.IsSolvingWithAlternative) return !HasOwner(issue);
        return !OwnerIsConnected(issue);
    }

    private bool HasOwner(IssueBase issue) => ownerResolver.TryGetOwnerControllerId(issue, out _);

    private bool IsOwnedBy(IssueBase issue, string controllerId) =>
        ownerResolver.TryGetOwnerControllerId(issue, out var owner) && owner == controllerId;

    private bool OwnerIsConnected(IssueBase issue)
    {
        return ownerResolver.TryGetOwnerControllerId(issue, out var controllerId)
            && playerManager.TryGetPlayer(controllerId, out var player)
            && playerManager.IsConnected(player);
    }
}
