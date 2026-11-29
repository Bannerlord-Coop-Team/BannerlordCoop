using Common;
using Common.Network;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using Helpers;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ILordsNeedsTutorService
{
    // Sends the owner's client the server's journal and dialogue flags
    void SendJournal(Quest quest);

    // Shows the gift message to the player the server is paying
    void NotifyReward(TextObject message);

    // Runs a quest listener as its owner, called inside IOutcomeDispatcher.RunAsOwners, and sends the journal if it changed
    void RunListener(Quest quest, Action<Quest> listener);

    // True while the hero is the pupil of an accepted quest
    bool IsTrainingPupil(Hero hero);

    // Runs the server's OnFinalize as the owner, null when no swap is needed
    IDisposable EnterFinalizeScope(Quest quest);

    // Ends a running quest whose issue is dismissed, so the pupil leaves and the focus bonuses go
    void FinalizeDismissedQuest(Issue issue, Quest quest);
}

internal sealed class LordsNeedsTutorService : ILordsNeedsTutorService
{
    private readonly IObjectManager objects;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IPlayerManager players;
    private readonly INetwork network;

    public LordsNeedsTutorService(IObjectManager objects, IIssueOwnerResolver ownerResolver, IPlayerManager players, INetwork network)
    {
        this.objects = objects;
        this.ownerResolver = ownerResolver;
        this.players = players;
        this.network = network;
    }

    public void NotifyReward(TextObject message)
    {
        if (ModInformation.IsClient || !players.TryGetPlayer(Hero.MainHero, out var player) ||
            !players.TryGetPeer(player.ControllerId, out var peer)) return;
        network.Send(peer, new NetworkTutorReward(message));
    }

    public void SendJournal(Quest quest)
    {
        if (ModInformation.IsClient || quest._startQuestLog == null) return;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !objects.TryGetId(quest.QuestGiver, out var giverId) ||
            !TryResolveOwner(issue, quest, out var owner, out _) || !players.TryGetPlayer(owner, out var player) ||
            !players.TryGetPeer(player.ControllerId, out var peer)) return;
        network.Send(peer, new NetworkTutorJournal(giverId, issue.StringId,
            quest._firstConversationInitialized, quest._questCompletedStartConversation, quest._showQuestFailedConversation,
            quest.JournalEntries.Select(entry => new IssueJournalEntry(entry)).ToArray()));
    }

    public void RunListener(Quest quest, Action<Quest> listener)
    {
        if (quest._startQuestLog == null) return;
        var count = quest.JournalEntries.Count;
        var progress = quest._startQuestLog.CurrentProgress;
        var ready = quest._questCompletedStartConversation;
        // Native capture takes the owner out of their party before raising the event, and vanilla's escape check reads MainParty
        using (new MainHeroSubstitutionScope(Hero.MainHero, OwnerParty(Hero.MainHero)))
            listener(quest);
        if (count != quest.JournalEntries.Count || progress != quest._startQuestLog.CurrentProgress ||
            ready != quest._questCompletedStartConversation) SendJournal(quest);
    }

    public bool IsTrainingPupil(Hero hero) => Campaign.Current.IssueManager.Issues.Values.OfType<Issue>()
        .Any(issue => issue.IsSolvingWithQuest && issue._youngHero == hero);

    public IDisposable EnterFinalizeScope(Quest quest)
    {
        // Succession finalizes as the outgoing player after their controller has been reassigned
        if (ResolvedMainHeroContext.ResolvedMainHero != null) return null;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !TryResolveOwner(issue, quest, out var owner, out var party) || owner == Hero.MainHero) return null;
        return new MainHeroSubstitutionScope(owner, party);
    }

    public void FinalizeDismissedQuest(Issue issue, Quest quest)
    {
        if (!TryResolveOwner(issue, quest, out var owner, out var party)) return;
        using (new MainHeroSubstitutionScope(owner, party))
        {
            // Ownerless dismissal skips the native giver-death cancellation log
            if (issue.IssueOwner.IsDead)
            {
                var log = new TextObject("{=rTvWdMXF}{DIED_HERO.LINK} died and your agreement with {?DIED_HERO.GENDER}her{?}him{\\?} canceled.");
                StringHelpers.SetCharacterProperties("DIED_HERO", issue.IssueOwner.CharacterObject, log);
                quest.AddLog(log);
            }
            quest.FinalizeQuest();
            quest.AfterFinalize();
        }
    }

    private bool TryResolveOwner(IssueBase issue, Quest quest, out Hero owner, out MobileParty party)
    {
        // At server startup the ownership registry is empty, but the pupil still names the owning clan
        if (!ownerResolver.TryResolveOwnerHero(issue, out owner)) owner = quest._youngHero.CompanionOf?.Leader;
        party = OwnerParty(owner);
        return owner != null;
    }

    private MobileParty OwnerParty(Hero owner) =>
        players.TryGetPlayer(owner, out var player) && objects.TryGetObject<MobileParty>(player.MobilePartyId, out var party)
            ? party : owner?.PartyBelongedTo;
}
