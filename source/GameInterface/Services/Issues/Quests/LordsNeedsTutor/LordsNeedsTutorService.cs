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
    // True while the hero is the pupil of an accepted quest
    bool IsTrainingPupil(Hero hero);

    // Runs the server's OnFinalize as the owner when the caller hasn't already set the owner context
    IDisposable EnterFinalizeScope(Quest quest);

    // Ends a running quest whose issue is dismissed, so the pupil leaves and the focus bonuses go
    void FinalizeDismissedQuest(Issue issue, Quest quest);
}

internal sealed class LordsNeedsTutorService : ILordsNeedsTutorService
{
    private static readonly ILogger Logger = LogManager.GetLogger<LordsNeedsTutorService>();

    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IIssueCancellationCoordinator cancellation;

    public LordsNeedsTutorService(IIssueOwnerResolver ownerResolver, IIssueCancellationCoordinator cancellation)
    {
        this.ownerResolver = ownerResolver;
        this.cancellation = cancellation;
    }

    public bool IsTrainingPupil(Hero hero) => Campaign.Current.IssueManager.Issues.Values.OfType<Issue>()
        .Any(issue => issue.IsSolvingWithQuest && issue._youngHero == hero);

    public IDisposable EnterFinalizeScope(Quest quest)
    {
        // Succession finalizes as the outgoing player after their controller has been reassigned
        if (ResolvedMainHeroContext.ResolvedMainHero != null) return null;
        var issue = IssueManager.GetIssueOfQuest(quest);
        if (issue == null || !TryResolveOwner(issue, out var owner, out var party))
        {
            Logger.Warning("Tutor quest {QuestId} has no resolved owner at finalization, its pupil may not be released", quest.StringId);
            return null;
        }
        if (owner == Hero.MainHero) return null;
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
