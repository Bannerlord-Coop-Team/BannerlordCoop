using Common.Logging;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor;

internal interface ILordsNeedsTutorService
{
    // Runs a quest listener that IOutcomeDispatcher.RunAsOwners hands over and sends the journal if the listener changed it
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
    private static readonly ILogger Logger = LogManager.GetLogger<LordsNeedsTutorService>();

    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IIssueCancellationCoordinator cancellation;
    private readonly ILordsNeedsTutorProgress progress;

    public LordsNeedsTutorService(IIssueOwnerResolver ownerResolver, IIssueCancellationCoordinator cancellation, ILordsNeedsTutorProgress progress)
    {
        this.ownerResolver = ownerResolver;
        this.cancellation = cancellation;
        this.progress = progress;
    }

    public void RunListener(Quest quest, Action<Quest> listener)
    {
        if (quest._startQuestLog == null) return;
        var count = quest.JournalEntries.Count;
        var progressBefore = quest._startQuestLog.CurrentProgress;
        var ready = quest._questCompletedStartConversation;
        listener(quest);
        var journalChanged = count != quest.JournalEntries.Count || progressBefore != quest._startQuestLog.CurrentProgress ||
            ready != quest._questCompletedStartConversation;
        if (journalChanged) progress.SendJournal(quest);
    }

    public bool IsTrainingPupil(Hero hero) => Campaign.Current.IssueManager.Issues.Values.OfType<Issue>()
        .Any(issue => issue.IsSolvingWithQuest && issue._youngHero == hero);

    public IDisposable EnterFinalizeScope(Quest quest)
    {
        // Succession finalizes as the outgoing player after their controller has been reassigned
        if (ResolvedMainHeroContext.ResolvedMainHero != null) return null;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !TryResolveOwner(issue, out var owner, out var party) || owner == Hero.MainHero) return null;
        return new MainHeroSubstitutionScope(owner, party);
    }

    public void FinalizeDismissedQuest(Issue issue, Quest quest)
    {
        if (!TryResolveOwner(issue, out var owner, out var party))
        {
            // At server startup the ownership registry is empty, but the pupil still names the owning clan
            owner = quest._youngHero.CompanionOf?.Leader;
            party = owner?.PartyBelongedTo;
        }

        if (owner == null)
        {
            Logger.Warning("{issue} has a running quest but no owning player, its pupil was not released", issue.StringId);
            return;
        }

        using (new MainHeroSubstitutionScope(owner, party))
        {
            // Ownerless dismissal skips the native giver-death cancellation log
            if (issue.IssueOwner.IsDead) quest.AddLog(cancellation.BuildGiverDeathLog(issue));
            quest.FinalizeQuest();
            quest.AfterFinalize();
        }
    }

    private bool TryResolveOwner(IssueBase issue, out Hero owner, out MobileParty party)
    {
        party = null;
        return ownerResolver.TryResolveOwnerHero(issue, out owner) && ownerResolver.TryResolveOwnerParty(issue, out party);
    }
}
