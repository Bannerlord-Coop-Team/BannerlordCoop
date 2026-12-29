using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Text;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy;

/// <summary>Keeps the village already named in the owner's opening journal entry.</summary>
internal class SnareTheWealthyQuestSolutionAcceptStrategy : IQuestSolutionAcceptStrategy
{
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;

    public SnareTheWealthyQuestSolutionAcceptStrategy(IObjectManager objects, IIssueOwnerResolver owners)
    {
        this.objects = objects;
        this.owners = owners;
    }

    public byte[] Capture(IssueBase issue)
    {
        if (!objects.TryGetIdWithLogging(((Quest)issue.IssueQuest)._targetSettlement, out var id))
            throw new InvalidOperationException("The ambush village has no network identity");
        return Encoding.UTF8.GetBytes(id);
    }

    public void Apply(IssueBase issue, byte[] captured)
    {
        if (ModInformation.IsClient) return;
        if (!owners.TryResolveOwnerHero(issue, out var owner) || owner.PartyBelongedTo == null)
            throw new InvalidOperationException("The escort owner has no party");

        // The shared check allows NotEnoughTroops because sent troops may already have left.
        using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
        {
            if (!issue.CanPlayerTakeQuestConditions(issue.IssueOwner, out _, out _, out _, out _))
                throw new InvalidOperationException("The owner can no longer escort the caravan");
        }

        if (!objects.TryGetObjectWithLogging<Settlement>(Encoding.UTF8.GetString(captured), out var village))
            throw new InvalidOperationException("The ambush village is missing");
        ((Quest)issue.IssueQuest)._targetSettlement = village;
    }
}
