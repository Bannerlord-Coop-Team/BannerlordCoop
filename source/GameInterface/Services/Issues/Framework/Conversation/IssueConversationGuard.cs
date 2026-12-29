using Common;
using Common.Network;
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

    private readonly HashSet<QuestBase> dialogueRequests = new(ReferenceComparer<QuestBase>.Instance);
    private int consequenceDepth;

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

    public void BeginConsequence() => consequenceDepth++;
    public void EndConsequence() => consequenceDepth--;

    public void NoteQuestRequest(QuestBase quest)
    {
        if (consequenceDepth > 0 && Campaign.Current.ConversationManager.IsConversationInProgress)
            dialogueRequests.Add(quest);
    }

    public void CloseQuestConversation(QuestBase quest)
    {
        var conversation = Campaign.Current.ConversationManager;
        if (conversation?.IsConversationInProgress != true) return;

        ConversationSentence LineAt(int index) => index >= 0 && index < conversation._sentences.Count
            ? conversation._sentences[index] : null;

        bool IsQuestReply(ConversationSentenceOption option)
        {
            var line = LineAt(option.SentenceNo);
            if (line?.InputToken != conversation.ActiveToken || line.Id != option.Id) return false;

            // Vanilla adds the question, but the giver's quest supplies the answer.
            return line.RelatedObject == quest ||
                (line.Id == "hero_task_given" && conversation.OneToOneConversationHero == quest.QuestGiver);
        }

        // Keep a hand-in's final line. A branch may only advance the dialogue, so protect fresh options too.
        if ((LineAt(conversation._currentSentence)?.RelatedObject == quest && !dialogueRequests.Contains(quest)) ||
            conversation.CurOptions?.Any(IsQuestReply) == true)
            conversation.EndConversation();
    }

    public void OnConversationEnded()
    {
        dialogueRequests.Clear();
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

    public void EndUnavailableAccept(Hero issueOwner)
    {
        MBInformationManager.AddQuickInformation(new TextObject(
            "{=str_coop_issue_quest_unavailable}This issue is no longer available as a quest."));

        // Vanilla ends the conversation after a player line whose output is close_window
        var conversation = Campaign.Current?.ConversationManager;
        if (conversation?.IsConversationInProgress == true && conversation.OneToOneConversationHero == issueOwner)
        {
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
