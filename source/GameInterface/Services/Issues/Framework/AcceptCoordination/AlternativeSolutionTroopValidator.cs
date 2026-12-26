using GameInterface.Services.Alleys;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.TroopRosters.Data;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Issues.Framework.AcceptCoordination;

/// <summary>
/// For validating troops being used as an alternate solution
/// </summary>
internal class AlternativeSolutionTroopValidator : IAlternativeSolutionTroopValidator
{
    private readonly IAlleyGarrisonData rosterData;
    private readonly IAlternativeSolutionHeroOverride heroOverride;

    public AlternativeSolutionTroopValidator(IAlleyGarrisonData rosterData, IAlternativeSolutionHeroOverride heroOverride)
    {
        this.rosterData = rosterData;
        this.heroOverride = heroOverride;
    }

    public TroopRosterElementData[] ToData(TroopRoster roster) => rosterData.ToData(roster);

    public bool AreValid(IssueBase issue, TroopRosterElementData[] troops)
    {
        var roster = rosterData.FromData(troops);

        // Vanilla scales the required troops by the companion in the sent troops, which arent applied yet
        using (heroOverride.Enter(issue, GetCompanion(roster)))
        {
            return issue.DoTroopsSatisfyAlternativeSolution(roster, out _);
        }
    }

    // Matches vanilla IssueBase.AlternativeSolutionHero, which picks the first hero in the sent troops.
    private Hero GetCompanion(TroopRoster roster)
    {
        foreach (var element in roster.GetTroopRoster())
        {
            if (element.Character.IsHero)
            {
                return element.Character.HeroObject;
            }
        }

        return null;
    }

    public void Apply(IssueBase issue, TroopRosterElementData[] troops)
    {
        issue.AlternativeSolutionSentTroops.Clear();
        issue.AlternativeSolutionSentTroops.Add(rosterData.FromData(troops));
    }

    public void ReturnToMainParty(IssueBase issue)
    {
        var memberRoster = MobileParty.MainParty.MemberRoster;

        foreach (var element in issue.AlternativeSolutionSentTroops.GetTroopRoster())
        {
            if (element.Character.IsHero && !memberRoster.Contains(element.Character))
            {
                memberRoster.AddToCounts(element.Character, 1);
            }
        }

        issue.AlternativeSolutionSentTroops.Clear();
    }

    public void ReturnTroopsToParty(MobileParty party, TroopRosterElementData[] troops)
    {
        foreach (var element in rosterData.FromData(troops).GetTroopRoster())
        {
            if (!element.Character.IsHero)
            {
                party.MemberRoster.Add(element);
            }
        }
    }
}
