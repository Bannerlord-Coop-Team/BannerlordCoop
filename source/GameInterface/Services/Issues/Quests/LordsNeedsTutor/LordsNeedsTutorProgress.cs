using Common.Network;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ILordsNeedsTutorProgress
{
    // Sends the owner's client the server's journal and dialogue flags
    void SendJournal(Quest quest);

    // Runs a relayed listener once training has started and sends the owner any journal changes.
    void RunAndSendJournalIfChanged(Quest quest, Action<Quest> listener);

    // Shows the gift message to the player the server is paying
    void NotifyReward(TextObject message);
}

internal sealed class LordsNeedsTutorProgress : ILordsNeedsTutorProgress
{
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver owners;
    private readonly IPlayerManager players;
    private readonly INetwork network;

    public LordsNeedsTutorProgress(IObjectManager objects, IIssueOwnerResolver owners, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.owners = owners;
        this.players = players;
        this.network = network;
    }

    public void RunAndSendJournalIfChanged(Quest quest, Action<Quest> listener)
    {
        // Accepting the quest raises OnNewCompanionAdded before it creates the training log.
        if (quest._startQuestLog == null) return;
        var count = quest.JournalEntries.Count;
        var progressBefore = quest._startQuestLog.CurrentProgress;
        var ready = quest._questCompletedStartConversation;
        listener(quest);
        if (!quest.IsOngoing) return; // OnFinalize already sent the ending journal.
        var journalChanged = count != quest.JournalEntries.Count || progressBefore != quest._startQuestLog.CurrentProgress ||
            ready != quest._questCompletedStartConversation;
        if (journalChanged) SendJournal(quest);
    }

    public void SendJournal(Quest quest)
    {
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetIdWithLogging(quest.QuestGiver, out var giverId) ||
            !owners.TryGetOwnerControllerId(issue, out var controllerId) || !players.TryGetPeer(controllerId, out var peer)) return;
        network.Send(peer, new NetworkTutorJournal(giverId, issue.StringId,
            firstConversation: quest._firstConversationInitialized,
            ready: quest._questCompletedStartConversation,
            failed: quest._showQuestFailedConversation,
            entries: quest.JournalEntries.Select(entry => new IssueJournalEntry(entry)).ToArray()));
    }

    public void NotifyReward(TextObject message)
    {
        // Vanilla shows the gift after the quest has ended and its issue is gone, so the owner comes from the branch's scope
        if (!players.TryGetPlayer(Hero.MainHero, out var player) || !players.TryGetPeer(player.ControllerId, out var peer)) return;
        network.Send(peer, new NetworkTutorReward(message));
    }
}
