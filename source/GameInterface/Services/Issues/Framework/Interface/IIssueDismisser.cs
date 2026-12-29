using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Finalizes issues and handles their sent troops outside vanilla's completion path.</summary>
public interface IIssueDismisser
{
    // Ends the issue without running any vanilla outcome, freeing companions it sent as troops
    void Dismiss(IssueBase issue);

    // Removes a saved quest copy without running its gameplay hooks or raising OnQuestCompleted.
    void DiscardQuest(QuestBase quest);

    // Drops sent companions whose death already ran without making them Dead, the way vanilla's return drops dead ones
    void LeaveBehindDeadCompanions(IssueBase issue);

    // Snapshots the companions still in the sent roster.
    Hero[] SentCompanions(IssueBase issue);

    // Dismiss, and when finalizing throws deactivates the issue, which leaves a companion the issue sent disabled
    void ForceRemove(IssueBase issue);

    // Vanilla's troop return, as the main hero
    void ReturnTroops(IssueBase issue);

    // Returns survivors to the owner scope's main party after activation interrupted the roster transfer.
    void ReturnSurvivingTroops(IssueBase issue);

    // Moves every sent troop into the party a quest's own return chose
    void MoveSentTroops(IssueBase issue, MobileParty party);
}
