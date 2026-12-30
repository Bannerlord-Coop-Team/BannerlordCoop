using GameInterface.Services.Issues.Framework.Finalization;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Framework.Interface;

/// <summary>Dispatches vanilla quest and issue outcomes and announces ended issues once.</summary>
public interface IOutcomeDispatcher
{
    // Whether vanilla may run the quest outcome. A client hands it to the server instead.
    // observed is the issue the server must announce after the outcome ran, null when nothing is to be announced.
    bool BeforeQuestOutcome(QuestBase quest, IssueOutcome outcome, out IssueBase observed, TextObject log = null);

    // Same for the outcomes vanilla finishes an issue with, announced only when the issue has no quest or its quest still runs
    bool BeforeIssueOutcome(IssueBase issue, IssueOutcome outcome, out IssueBase observed);

    bool BeforeQuestBranch(QuestBase quest, byte proof);

    // Only the server completes an alternative solution, as the owning player so vanilla finds a main hero
    bool BeforeAlternativeSolutionCompletion(IssueBase issue, out IDisposable owner);

    void After(IssueBase observed, IssueOutcome outcome);

    // Records vanilla's actual completion detail, which may differ from the method that began the ending.
    void ObserveQuestCompletion(QuestBase quest, QuestBase.QuestCompleteDetails detail);

    // Unwinds one quest completion call, announcing only after its outermost successful return.
    void AfterQuestOutcome(QuestBase quest, IssueBase observed, Exception exception);

    void AfterAlternativeSolutionCompletion(IssueBase issue, IDisposable owner);

    // Publishes an issue outcome once it has left the manager.
    // Pass the giver ID captured before the ending cleared it, or leave it null to resolve it from the issue.
    void AnnounceIfEnded(IssueBase issue, IssueOutcome outcome, string issueOwnerId = null);

    // Server: runs a vanilla quest listener on every running quest of that type, as its owning player.
    // MobileParty.MainParty is the owner's party or null. PartyBase.MainParty throws when it is null.
    void RunAsOwners<TQuest>(Action<TQuest> listener) where TQuest : QuestBase;

    // Server: same, only on the quests that player owns
    void RunAsOwner<TQuest>(Hero owner, Action<TQuest> listener) where TQuest : QuestBase;
}
