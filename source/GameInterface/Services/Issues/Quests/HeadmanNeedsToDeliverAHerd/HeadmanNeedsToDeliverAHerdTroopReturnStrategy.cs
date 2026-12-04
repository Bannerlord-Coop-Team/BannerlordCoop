using GameInterface.Services.Issues.Framework.Interface;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Quests.HeadmanNeedsToDeliverAHerd;

/// <summary>Activates the herd's sent companions and sends the troops back to the owner's party.</summary>
internal class HeadmanNeedsToDeliverAHerdTroopReturnStrategy : ITroopReturnStrategy
{
    public MobileParty PrepareTroopReturn(IssueBase issue)
    {
        // Completion and cancellation establish the current owner's scope, including after heir replacement.
        var party = MobileParty.MainParty;
        if (party == null) return null;

        foreach (var element in issue.AlternativeSolutionSentTroops.GetTroopRoster())
        {
            if (element.Character.IsHero)
                element.Character.HeroObject.ChangeState(Hero.CharacterStates.Active);
        }
        return party;
    }
}
