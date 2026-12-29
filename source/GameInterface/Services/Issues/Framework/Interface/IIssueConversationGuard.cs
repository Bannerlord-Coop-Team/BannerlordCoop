using System;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Issues.Framework.Interface;

internal interface IIssueConversationGuard
{
    // Runs a removal of the giver's issue or its quest now, or once this player's conversation with the giver ends
    void RunWhenNotTalkingTo(Action removal, string issueOwnerId);

    // Runs now, or behind work still waiting for any of these givers, so their messages apply in the order they came
    void RunInOrder(Action apply, params string[] issueOwnerIds);

    // Only a request made by a dialogue consequence can finish the quest in that conversation.
    void BeginConsequence();
    void EndConsequence();
    int ChoiceConversationId { get; }
    void CloseQuestConversation(QuestBase quest, int choiceConversationId);

    void OnConversationEnded();

    // Tells the player the issue is gone, and closes their conversation with the giver after the accept line
    void EndUnavailableAccept(Hero issueOwner);
}
