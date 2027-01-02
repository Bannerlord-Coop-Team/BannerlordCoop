using Common;
using Common.Logging;
using Common.Network;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Serilog;
using System.Linq;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LandLordNeedsManualLaborersIssueBehavior.LandLordNeedsManualLaborersIssueQuest;

namespace GameInterface.Services.Issues.Quests.LandLordNeedsManualLaborers;

internal interface ILandLordNeedsManualLaborersProgress
{
    /// <summary>Server only: sends the quest's delivered prisoners and the headman's offer to its owner.</summary>
    void Send(Quest quest);
}

/// <summary>
/// Sends the server's count of delivered prisoners and the headman's offer to the owner, whose dialog reads them.
/// The owner's own count runs ahead of the server's until this arrives.
/// </summary>
internal class LandLordNeedsManualLaborersProgress : ILandLordNeedsManualLaborersProgress
{
    private static readonly ILogger Logger = LogManager.GetLogger<LandLordNeedsManualLaborersProgress>();

    private readonly INetwork network;
    private readonly IObjectManager objectManager;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager players;

    public LandLordNeedsManualLaborersProgress(INetwork network, IObjectManager objectManager,
        IIssueOwnerResolver ownerResolver, IPlayerManager players)
    {
        this.network = network;
        this.objectManager = objectManager;
        this.ownerResolver = ownerResolver;
        this.players = players;
    }

    public void Send(Quest quest)
    {
        if (ModInformation.IsClient) return;

        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objectManager.TryGetIdWithLogging(issue.IssueOwner, out var giverId)) return;

        // The mirrored progress row is the only one with the requested count as its range
        quest.JournalEntries.FirstOrDefault(log => log.Range == quest._requestedPrisonerCount)?
            .UpdateCurrentProgress(quest._deliveredPrisonerCount);

        if (!ownerResolver.TryGetOwnerControllerId(issue, out var controllerId) || !players.TryGetPeer(controllerId, out var peer))
        {
            Logger.Warning("Found no owner peer for {issue}, its prisoner delivery progress was not sent", issue.StringId);
            return;
        }

        network.Send(peer, new NetworkLandLordLaborersProgress(giverId, issue.StringId, quest._deliveredPrisonerCount,
            quest._rewardGold, quest._playerReachedMaximumAmount, quest._counterOfferGiven, quest._shareProfit));
    }
}
