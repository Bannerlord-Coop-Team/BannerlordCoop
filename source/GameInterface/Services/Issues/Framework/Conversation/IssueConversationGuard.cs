using Common;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace GameInterface.Services.Issues.Framework.Conversation;

/// <summary>
/// Keeps a player's open conversation with an issue giver answerable. The options on screen point at dialog lines
/// by index, and the accept line's answer comes from the quest, so removing the issue or its quest under them leaves
/// the chosen line without an answer. Later messages for that giver wait behind the removal, so they keep their order.
/// </summary>
internal sealed class IssueConversationGuard : IIssueConversationGuard
{
    private readonly IObjectManager objectManager;
    private readonly List<(string[] IssueOwnerIds, Action Apply)> waiting = new();

    public IssueConversationGuard(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public void RunWhenNotTalkingTo(Action removal, string issueOwnerId)
    {
        if (IsTalkingTo(issueOwnerId))
        {
            waiting.Add((new[] { issueOwnerId }, removal));
            return;
        }

        RunInOrder(removal, issueOwnerId);
    }

    public void RunInOrder(Action apply, params string[] issueOwnerIds)
    {
        if (waiting.Any(entry => entry.IssueOwnerIds.Any(issueOwnerIds.Contains)))
        {
            waiting.Add((issueOwnerIds, apply));
            return;
        }

        apply();
    }

    public void CloseConversationShowingQuestReply(QuestBase quest)
    {
        var conversation = Campaign.Current.ConversationManager;
        if (!conversation.IsConversationInProgress) return;

        if (HasVisibleQuestReply(conversation, quest))
            conversation.EndConversation();
    }

    internal static bool HasVisibleQuestReply(ConversationManager conversation, QuestBase quest)
    {
        if (conversation.CurOptions == null) return false;

        foreach (var option in conversation.CurOptions)
        {
            if (option.SentenceNo < 0 || option.SentenceNo >= conversation._sentences.Count) continue;
            var line = conversation._sentences[option.SentenceNo];

            // CurOptions can still hold the previous step's replies while the NPC speaks.
            if (line.InputToken != conversation.ActiveToken || line.Id != option.Id) continue;

            // Vanilla supplies the task question, but the giver's quest supplies its answer.
            var isQuestReply = line.RelatedObject == quest;
            var asksAboutQuest = line.OutputToken == conversation.GetStateIndex(QuestManager.QuestDiscussToken) &&
                conversation.OneToOneConversationHero == quest.QuestGiver;
            if (isQuestReply || asksAboutQuest) return true;
        }

        return false;
    }

    public void OnConversationEnded()
    {
        if (waiting.Count == 0) return;

        var stillWaiting = new HashSet<string>();
        var index = 0;

        while (index < waiting.Count)
        {
            var entry = waiting[index];

            // Anything behind work that has to keep waiting keeps waiting too, so each giver's order holds
            if (entry.IssueOwnerIds.Any(id => stillWaiting.Contains(id) || IsTalkingTo(id)))
            {
                stillWaiting.UnionWith(entry.IssueOwnerIds);
                index++;
                continue;
            }

            waiting.RemoveAt(index);
            GameThread.RunSafe(entry.Apply, context: nameof(IssueConversationGuard));
        }
    }

    // DoOption defers the giver's answer until OnConversationActivate.
    public void PauseOffer(Hero giver)
    {
        if (IsTalkingTo(giver)) Campaign.Current.ConversationManager.OnConversationDeactivate();
    }

    public void ResumeOffer(Hero giver)
    {
        if (IsTalkingTo(giver)) Campaign.Current.ConversationManager.OnConversationActivate();
    }

    public void CloseOffer(Hero giver)
    {
        var conversation = Campaign.Current.ConversationManager;
        // A forced exit must not continue the option in the next conversation.
        conversation._executeDoOptionContinue = false;
        if (!IsTalkingTo(giver)) return;

        EndUnavailableAccept(giver);
        conversation.EndConversation();
    }

    private static bool IsTalkingTo(Hero giver)
    {
        var conversation = Campaign.Current?.ConversationManager;
        return conversation?.IsConversationInProgress == true && conversation.OneToOneConversationHero == giver;
    }

    public void EndUnavailableAccept(Hero issueOwner)
    {
        MBInformationManager.AddQuickInformation(new TextObject(
            "{=str_coop_issue_quest_unavailable}This issue is no longer available as a quest."));

        // Vanilla ends the conversation after a player line whose output is close_window
        if (IsTalkingTo(issueOwner))
        {
            var conversation = Campaign.Current.ConversationManager;
            conversation.ActiveToken = conversation.GetStateIndex("close_window");
        }
    }

    private bool IsTalkingTo(string issueOwnerId)
    {
        var conversation = Campaign.Current?.ConversationManager;
        return conversation?.IsConversationInProgress == true &&
            objectManager.TryGetId(conversation.OneToOneConversationHero, out var heroId) && heroId == issueOwnerId;
    }
}
