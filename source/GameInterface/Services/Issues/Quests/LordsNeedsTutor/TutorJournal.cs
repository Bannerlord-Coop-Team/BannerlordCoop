using Common;
using Common.Network;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ITutorJournal
{
    void Send(Quest quest);
    void NotifyReward(TextObject message);
}

internal sealed class TutorJournal : ITutorJournal
{
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager players;
    private readonly INetwork network;

    public TutorJournal(IObjectManager objects, IIssueOwnerResolver ownerResolver, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.ownerResolver = ownerResolver;
        this.players = players;
        this.network = network;
    }

    public void NotifyReward(TextObject message)
    {
        if (ModInformation.IsClient || !objects.TryGetId(Hero.MainHero, out var heroId)) return;
        var player = players.Players.FirstOrDefault(candidate => candidate.HeroId == heroId);
        if (player != null && players.TryGetPeer(player.ControllerId, out var peer))
            network.Send(peer, new NetworkTutorReward(message));
    }

    public void Send(Quest quest)
    {
        if (ModInformation.IsClient || quest._startQuestLog == null) return;
        var issue = TaleWorlds.CampaignSystem.Issues.IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetId(quest.QuestGiver, out var giverId)) return;
        if (!ownerResolver.TryGetOwnerControllerId(issue, out var controller))
        {
            var owner = quest._youngHero.CompanionOf?.Leader;
            if (owner == null || !objects.TryGetId(owner, out var ownerId)) return;
            controller = players.Players.FirstOrDefault(player => player.HeroId == ownerId)?.ControllerId;
            if (controller == null) return;
        }
        if (!players.TryGetPeer(controller, out var peer)) return;
        network.Send(peer, new NetworkTutorJournal(giverId, issue.StringId,
            quest._firstConversationInitialized, quest._questCompletedStartConversation, quest._showQuestFailedConversation,
            quest.JournalEntries.Select(entry => new IssueJournalEntry(entry)).ToArray()));
    }
}
