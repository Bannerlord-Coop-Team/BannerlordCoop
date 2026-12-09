using Common.Logging;
using Common.Network;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.GangLeaderNeedsRecruitsIssueBehavior.GangLeaderNeedsRecruitsIssueQuest;

namespace GameInterface.Services.Issues.Quests.GangLeaderNeedsRecruits;

/// <summary>Tells the server, from the owner's client, that the next party screen commit is a recruit hand-in.</summary>
internal interface IGangRecruitsHandInRequester
{
    void RequestHandIn(Quest quest);
}

internal class GangRecruitsHandInRequester : IGangRecruitsHandInRequester
{
    private static readonly ILogger Logger = LogManager.GetLogger<GangRecruitsHandInRequester>();

    private readonly INetwork network;
    private readonly IObjectManager objectManager;

    public GangRecruitsHandInRequester(INetwork network, IObjectManager objectManager)
    {
        this.network = network;
        this.objectManager = objectManager;
    }

    public void RequestHandIn(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null)
        {
            Logger.Warning("Found no issue for {quest}, the recruit hand-in was not sent", quest.StringId);
            return;
        }

        if (!objectManager.TryGetIdWithLogging(issue.IssueOwner, out var issueOwnerId))
        {
            return;
        }

        network.SendAll(new RequestGangRecruitsHandIn(issueOwnerId, issue.StringId));
    }
}
