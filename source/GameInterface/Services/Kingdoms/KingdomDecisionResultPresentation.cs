using Common.Logging;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;

namespace GameInterface.Services.Kingdoms
{
    public interface IKingdomDecisionIdentity
    {
        KingdomDecision Decision { get; }
        string KingdomId { get; }
        int DecisionIndex { get; }
    }

    public interface IKingdomDecisionResultPresentation
    {
        void ShowOrQueue(
            IKingdomDecisionIdentity state,
            string outcomeKey,
            List<DecisionItemBaseVM> activeItems,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyOutcomes);
        bool TryGetPending(out KingdomDecision decision);
        bool TryShowPending(DecisionItemBaseVM item);
        bool IsShowing(DecisionItemBaseVM item);
        void Remove(DecisionItemBaseVM item);
        void Reset();
    }

    /// <summary>Shows the server's fief winner on open ballots or when the next ballot opens.</summary>
    internal sealed class KingdomDecisionResultPresentation : IKingdomDecisionResultPresentation
    {
        private static readonly ILogger Logger = LogManager.GetLogger<KingdomDecisionResultPresentation>();
        private readonly KingdomDecisionResultQueue<DecisionItemBaseVM> results = new();
        private readonly IKingdomDecisionOutcomeResolver outcomeResolver;
        private readonly IObjectManager objectManager;
        private readonly IKingdomDecisionRoundPresentation roundPresentation;

        public KingdomDecisionResultPresentation(
            IKingdomDecisionOutcomeResolver outcomeResolver,
            IObjectManager objectManager,
            IKingdomDecisionRoundPresentation roundPresentation)
        {
            this.outcomeResolver = outcomeResolver;
            this.objectManager = objectManager;
            this.roundPresentation = roundPresentation;
        }

        public void ShowOrQueue(
            IKingdomDecisionIdentity state,
            string outcomeKey,
            List<DecisionItemBaseVM> activeItems,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyOutcomes)
        {
            bool shown = false;
            foreach (DecisionItemBaseVM item in activeItems.ToArray())
            {
                if (!item.IsActive || item.KingdomDecisionMaker._decision != state.Decision) continue;
                if (TryShow(item)) shown = true;
            }

            if (!shown)
            {
                // The decision can leave the vote manager before the player opens the result.
                results.Enqueue(state.Decision, isEligible, item =>
                {
                    applyOutcomes(item);
                    return TryShow(item);
                });
            }

            bool TryShow(DecisionItemBaseVM item)
            {
                KingdomElection election = item.KingdomDecisionMaker;
                // Vanilla marks the winner by reference to an option on this ballot.
                if (!outcomeResolver.TryGetOutcomeByKey(outcomeKey, election, objectManager, out DecisionOutcome winner))
                {
                    Logger.Warning("Could not show fief winner {OutcomeKey} on the ballot for {KingdomId} decision {DecisionIndex}",
                        outcomeKey, state.KingdomId, state.DecisionIndex);
                    return false;
                }

                activeItems.Remove(item);
                results.MarkShowing(item);
                // ExecuteDone reads _chosenOutcome, and _finalSelectionDone keeps voting disabled.
                election._chosenOutcome = winner;
                item._finalSelectionDone = true;
                item.CanEndDecision = false;
                item.TitleText = roundPresentation.GetBaseDecisionTitle(item);
                item.OnKingdomDecisionConcluded(election._decision, winner, isPlayerInvolved: true);
                return true;
            }
        }

        public bool TryGetPending(out KingdomDecision decision) => results.TryGetPending(out decision);
        public bool TryShowPending(DecisionItemBaseVM item) => results.TryShowPending(item.KingdomDecisionMaker._decision, item);
        public bool IsShowing(DecisionItemBaseVM item) => results.IsShowing(item);
        public void Remove(DecisionItemBaseVM item) => results.Remove(item);
        public void Reset() => results.Reset();
    }

    /// <summary>Tracks pending and displayed fief results independently of the ballot view model.</summary>
    internal sealed class KingdomDecisionResultQueue<TItem>
    {
        private readonly Queue<(KingdomDecision Decision, Func<bool> IsEligible, Func<TItem, bool> Show)> pending = new();
        private readonly HashSet<TItem> displayed = new();

        public void Enqueue(KingdomDecision decision, Func<bool> isEligible, Func<TItem, bool> show)
        {
            pending.Enqueue((decision, isEligible, show));
        }

        public bool TryGetPending(out KingdomDecision decision)
        {
            foreach (var result in pending)
            {
                if (!result.IsEligible()) continue;

                decision = result.Decision;
                return true;
            }

            decision = null;
            return false;
        }

        public bool TryShowPending(KingdomDecision decision, TItem item)
        {
            while (pending.Count > 0)
            {
                var result = pending.Peek();
                if (!result.IsEligible())
                {
                    pending.Dequeue();
                    continue;
                }

                if (result.Decision != decision) return false;

                pending.Dequeue();
                return result.Show(item);
            }

            return false;
        }

        public void MarkShowing(TItem item) => displayed.Add(item);
        public bool IsShowing(TItem item) => displayed.Contains(item);
        public void Remove(TItem item) => displayed.Remove(item);

        public void Reset()
        {
            pending.Clear();
            displayed.Clear();
        }
    }
}
