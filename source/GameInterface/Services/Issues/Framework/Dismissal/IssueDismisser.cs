using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Issues.Framework.Dismissal;

/// <summary>
/// Finalizes issues directly and manages their sent troops and companions when vanilla's outcome path cannot run.
/// </summary>
internal class IssueDismisser : IIssueDismisser
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueDismisser>();

    public void Dismiss(IssueBase issue)
    {
        // Finalizing an issue already out would clear its giver's next issue
        if (!IsInManager(issue)) return;

        if (issue.IsSolvingWithAlternative)
        {
            LeaveBehindDeadCompanions(issue);
            var settlement = issue.IssueOwner?.CurrentSettlement ?? issue.IssueOwner?.HomeSettlement;

            foreach (var element in issue.AlternativeSolutionSentTroops.GetTroopRoster())
            {
                if (element.Character.IsHero && element.Character.HeroObject.HeroState == Hero.CharacterStates.Disabled)
                {
                    FreeCompanion(element.Character.HeroObject, settlement);
                }
            }
        }

        issue.IssueFinalized();
    }

    public void LeaveBehindDeadCompanions(IssueBase issue)
    {
        var troops = issue.AlternativeSolutionSentTroops;
        for (var index = troops.Count - 1; index >= 0; index--)
        {
            var hero = troops.GetCharacterAtIndex(index).HeroObject;
            if (hero == null) continue;
            // Vanilla drops Dead heroes, and one whose death cleared it without making it Dead throws in OnHeroActivated
            var deathAlreadyRan = hero.IsDead || hero.HeroDeveloper == null;
            if (!deathAlreadyRan) continue;

            Logger.Warning("Leaving {hero} sent for {issue} behind, its death already ran", hero.StringId, issue.StringId);
            var element = troops.GetElementCopyAtIndex(index);
            troops.AddToCounts(hero.CharacterObject, -element.Number, woundedCount: -element.WoundedNumber);
        }
    }

    // DeactivateIssue clears the hero's pointer before it removes the issue, so only the manager says it is out
    public bool IsInManager(IssueBase issue) =>
        Campaign.Current.IssueManager.Issues.TryGetValue(issue.IssueOwner, out var registered) &&
        ReferenceEquals(registered, issue);

    public void ForceRemove(IssueBase issue)
    {
        try
        {
            Dismiss(issue);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Finalizing {issue} failed during forced removal", issue.StringId);
        }

        if (IsInManager(issue))
        {
            Logger.Warning("Finalizing {issue} failed, it is only deactivated so what its quest spawned can stay on the map", issue.StringId);
            // With its quest still attached, DeactivateIssue would cancel that quest again instead of removing the issue
            issue.IssueQuest = null;
            Campaign.Current.IssueManager.DeactivateIssue(issue);
        }
    }

    public void ReturnTroops(IssueBase issue) => Campaign.Current.IssueManager.TryToMakeTroopsReturn(issue);

    public void ReturnSurvivingTroops(IssueBase issue)
    {
        var roster = MobileParty.MainParty.MemberRoster;
        foreach (var element in issue.AlternativeSolutionSentTroops.GetTroopRoster())
        {
            var survived = !element.Character.IsHero || element.Character.HeroObject.IsActive;
            if (survived) roster.Add(element);
        }
    }

    private static void FreeCompanion(Hero companion, Settlement settlement)
    {
        if (settlement == null)
        {
            companion.ChangeState(Hero.CharacterStates.Active);
            return;
        }

        TeleportHeroAction.ApplyImmediateTeleportToSettlement(companion, settlement);
    }
}
