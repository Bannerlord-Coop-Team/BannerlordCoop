using Common;
using Common.Logging;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using Helpers;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Localization;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace GameInterface.Services.Issues.Framework.Dispatch;

/// <summary>Keeps cancellation out of vanilla's ownerless deferred troop return queue.</summary>
internal class IssueCancellationCoordinator : IIssueCancellationCoordinator
{
    private static readonly ILogger Logger = LogManager.GetLogger<IssueCancellationCoordinator>();
    private static readonly TextObject HeirCancelLog = new TextObject(
        "{=bYdhYidf}The quest was canceled because your clan leader, who made the original agreement, is no longer head of the clan.");
    private readonly IQuestTypeRegistry registry;
    private readonly IIssueResolver issues;
    private readonly IIssueOwnerResolver ownerResolver;
    private readonly IIssueEndingCoordinator endings;
    private readonly IOutcomeDispatcher outcomes;
    private readonly Dictionary<IssueBase, PendingCancellation> pending = new();

    /// <summary>Keeps the original giver-death listener with its quest until the owner has a party again.</summary>
    private sealed class PendingCancellation
    {
        public TextObject Log;
        public QuestBase GiverQuest;
        public Action OnGiverDeath;

        public bool IsCurrent(IssueBase issue) => issue.IssueOwner?.Issue == issue &&
            (GiverQuest == null || (issue.IssueQuest == GiverQuest && GiverQuest.IsOngoing));
    }

    public IssueCancellationCoordinator(IQuestTypeRegistry registry, IIssueResolver issues, IIssueOwnerResolver ownerResolver,
        IIssueEndingCoordinator endings, IOutcomeDispatcher outcomes)
    {
        this.registry = registry;
        this.issues = issues;
        this.ownerResolver = ownerResolver;
        this.endings = endings;
        this.outcomes = outcomes;
    }

    public bool IsPending(IssueBase issue) => issue != null && pending.ContainsKey(issue);

    public void DeferGiverDeath(IssueBase issue, Action listener)
    {
        var retry = pending[issue];
        retry.GiverQuest = issue.IssueQuest;
        retry.OnGiverDeath = listener;
    }

    private PendingCancellation GetOrAddPending(IssueBase issue)
    {
        if (!pending.TryGetValue(issue, out var retry))
        {
            retry = new PendingCancellation();
            pending.Add(issue, retry);
        }
        return retry;
    }

    public bool BeforeGiverDeath(Hero victim, out IDisposable owner)
    {
        owner = null;
        var issue = victim.Issue;
        if (issue == null) return true;
        if (!PrepareCancellation(issue, out owner))
        {
            if (CanRetry(issue))
                GetOrAddPending(issue).Log = BuildGiverDeathLog(issue);
            return false;
        }

        return true;
    }

    public bool BeforeGiverOwnerChange(IssueBase issue, Hero deadOwner)
    {
        if (deadOwner == null || !deadOwner.IsDead || issue == null || issue.IssueOwner != deadOwner ||
            issue.IssueQuest == null || !issue.IssueQuest.IsOngoing || !registry.IsRegistered(issue.GetType()))
        {
            return true;
        }

        if (!PrepareCancellation(issue, out var owner))
        {
            if (ModInformation.IsServer && issue.IssueOwner?.Issue == issue && issue.IssueQuest?.IsOngoing == true)
                GetOrAddPending(issue).Log = BuildGiverDeathLog(issue);

            // Keep the dead giver attached while the owner-party retry is pending.
            return false;
        }

        endings.EndAsOwner(issue, IssueOutcome.QuestCancel, () => CancelQuestAndIssue(issue, BuildGiverDeathLog(issue)), owner);
        return false;
    }

    public void CancelForPlayerDeath(string controllerId, Hero oldHero, MobileParty originalParty)
    {
        if (ModInformation.IsClient) return;

        foreach (var issue in issues.RegisteredIssues())
        {
            var quest = issue.IssueQuest;
            if (quest == null || !quest.IsOngoing || quest.IsSpecialQuest ||
                !ownerResolver.TryGetOwnerControllerId(issue, out var owner) || owner != controllerId) continue;

            // The controller is still here, so the quest's journal row ends as a cancel instead of being dropped.
            // EndAsOwner disposes the scope once the ending is done.
            var ownerScope = new MainHeroSubstitutionScope(oldHero, originalParty);
            endings.EndAsOwner(issue, IssueOutcome.QuestCancel, () => CancelQuestAndIssue(issue, HeirCancelLog), ownerScope);
        }
    }

    public bool BeforeCancellation(IssueBase issue, TextObject log, out IDisposable owner)
    {
        pending.TryGetValue(issue, out var retry);
        if (!PrepareCancellation(issue, out owner))
        {
            if (log != null && CanRetry(issue)) GetOrAddPending(issue).Log = log;
            return false;
        }

        if (issue.IssueQuest != null && issue.IssueQuest.IsOngoing && registry.IsRegistered(issue.GetType()))
        {
            // PrepareCancellation opens the owner scope and removes the retry before the listener can re-enter.
            if (retry?.OnGiverDeath != null)
            {
                if (!retry.IsCurrent(issue)) return false;
                retry.OnGiverDeath();
                if (!retry.IsCurrent(issue)) return false;
            }

            // OnQuestCompleted ends the issue; letting the enclosing issue method run would end it twice.
            CancelQuestAndIssue(issue, log);
            outcomes.After(issue, IssueOutcome.QuestCancel);
            return false;
        }

        return true;
    }

    private bool PrepareCancellation(IssueBase issue, out IDisposable owner)
    {
        owner = null;
        if (!registry.IsRegistered(issue.GetType())) return true;

        if (ModInformation.IsClient)
        {
            if (!QuestEndingReplay.IsActive) return false;
            // Troops are already returned by the server; replay only detaches this issue.
            if (issue.IssueQuest == null && issue.IsSolvingWithAlternative)
            {
                issue.IssueFinalized();
                return false;
            }
            return true;
        }

        if (issue.IssueOwner.Issue != issue)
        {
            pending.Remove(issue);
            return false;
        }

        // OnQuestCompleted only detaches the already finalized quest; its consequences have run.
        if (issue.IssueQuest != null && !issue.IssueQuest.IsOngoing) return true;

        if (issue.IssueQuest == null && !issue.IsSolvingWithAlternative) return true;

        if (!ownerResolver.TryResolveOwnerHero(issue, out var ownerHero))
        {
            pending.Remove(issue);
            endings.EndWithoutOwner(issue, IssueOutcome.QuestCancel);
            return false;
        }

        if (ownerHero.PartyBelongedTo == null)
        {
            GetOrAddPending(issue);
            return false;
        }

        var scope = new MainHeroSubstitutionScope(ownerHero, ownerHero.PartyBelongedTo);
        try
        {
            if (issue.IsSolvingWithAlternative && !Campaign.Current.Models.IssueModel.CanTroopsReturnFromAlternativeSolution())
            {
                GetOrAddPending(issue);
                return false;
            }

            pending.Remove(issue);
            owner = scope;
            return true;
        }
        finally
        {
            if (owner == null) scope.Dispose();
        }
    }

    private bool CanRetry(IssueBase issue) =>
        ModInformation.IsServer && issue.IssueOwner?.Issue == issue &&
        registry.IsRegistered(issue.GetType()) &&
        (issue.IssueQuest?.IsOngoing == true || issue.IsSolvingWithAlternative);

    public void Retry()
    {
        if (ModInformation.IsClient) return;

        foreach (var entry in pending.ToList())
        {
            var issue = entry.Key;
            try
            {
                if (!entry.Value.IsCurrent(issue))
                {
                    pending.Remove(issue);
                    continue;
                }

                issue.CompleteIssueWithCancel(entry.Value.Log);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Retrying cancellation of {issue} failed", issue.StringId);
            }
        }
    }

    public TextObject BuildGiverDeathLog(IssueBase issue)
    {
        var text = new TextObject("{=rTvWdMXF}{DIED_HERO.LINK} died and your agreement with {?DIED_HERO.GENDER}her{?}him{\\?} canceled.");
        try
        {
            StringHelpers.SetCharacterProperties("DIED_HERO", issue.IssueOwner.CharacterObject, text);
        }
        catch (NullReferenceException e)
        {
            // Keep the cancellation moving if the giver's encyclopedia link cannot be built.
            Logger.Warning(e, "Could not link the dead giver of {issue}", issue.StringId);
        }
        return text;
    }

    private static void CancelQuestAndIssue(IssueBase issue, TextObject log)
    {
        var quest = issue.IssueQuest;
        if (quest != null && quest.IsOngoing)
            quest.CompleteQuestWithCancel(log);

        if (issue.IssueOwner?.Issue == issue)
            issue.IssueFinalized();
    }
}
