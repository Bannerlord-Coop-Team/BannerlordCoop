using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using System;
using TaleWorlds.CampaignSystem.Issues;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

// Only the server pays the gift, so the quest's own roll needs no capture
internal sealed class LordsNeedsTutorQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    private readonly IIssueOwnerResolver ownerResolver;
    public LordsNeedsTutorQuestSolutionAcceptStrategy(IIssueOwnerResolver ownerResolver) => this.ownerResolver = ownerResolver;

    public byte[] Capture(IssueBase issue) => Array.Empty<byte>();

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (ModInformation.IsClient || issue.IssueQuest is not Quest quest || quest._startQuestLog != null) return;
        if (!ownerResolver.TryResolveOwnerHero(issue, out var owner) || !ownerResolver.TryResolveOwnerParty(issue, out var party))
            throw new InvalidOperationException("Tutor quest has no owner");
        using (new MainHeroSubstitutionScope(owner, party)) quest.QuestAcceptedConsequences();
    }
}
