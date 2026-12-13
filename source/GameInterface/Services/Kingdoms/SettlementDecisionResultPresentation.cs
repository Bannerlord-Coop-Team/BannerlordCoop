using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;

namespace GameInterface.Services.Kingdoms
{
    public interface ISettlementDecisionResultPresentation
    {
        void ShowOrQueue(
            KingdomDecision decision,
            string outcomeKey,
            IReadOnlyList<DecisionItemBaseVM> activeItems,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyQueuedOutcomes,
            Action<DecisionItemBaseVM> onShowing,
            Action onMissingWinner);
        bool TryGetPending(out KingdomDecision decision);
        bool TryShowPending(DecisionItemBaseVM item);
        bool IsShowing(DecisionItemBaseVM item);
        void StopShowing(DecisionItemBaseVM item);
        void Reset();
    }

    /// <summary>Shows the server's fief winner on open ballots or when the next ballot opens.</summary>
    internal sealed class SettlementDecisionResultPresentation : ISettlementDecisionResultPresentation
    {
        private readonly SettlementDecisionResultQueue<DecisionItemBaseVM> results = new();
        private readonly IKingdomDecisionOutcomeResolver outcomeResolver;
        private readonly IObjectManager objectManager;
        private readonly IKingdomDecisionRoundPresentation roundPresentation;

        public SettlementDecisionResultPresentation(
            IKingdomDecisionOutcomeResolver outcomeResolver,
            IObjectManager objectManager,
            IKingdomDecisionRoundPresentation roundPresentation)
        {
            this.outcomeResolver = outcomeResolver;
            this.objectManager = objectManager;
            this.roundPresentation = roundPresentation;
        }

        public void ShowOrQueue(
            KingdomDecision decision,
            string outcomeKey,
            IReadOnlyList<DecisionItemBaseVM> activeItems,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyQueuedOutcomes,
            Action<DecisionItemBaseVM> onShowing,
            Action onMissingWinner)
        {
            bool shown = false;
            foreach (DecisionItemBaseVM item in activeItems)
            {
                if (!item.IsActive || item.KingdomDecisionMaker._decision != decision) continue;
                if (TryShow(item)) shown = true;
            }

            if (!shown)
            {
                // The decision can leave the vote manager before the player opens the result.
                results.Enqueue(decision, isEligible, item =>
                {
                    applyQueuedOutcomes(item);
                    return TryShow(item);
                });
            }

            bool TryShow(DecisionItemBaseVM item)
            {
                KingdomElection election = item.KingdomDecisionMaker;
                // Vanilla marks the winner by reference to an option on this ballot.
                if (!outcomeResolver.TryGetOutcomeByKey(outcomeKey, election, objectManager, out DecisionOutcome winner))
                {
                    onMissingWinner();
                    return false;
                }

                onShowing(item);
                results.MarkShowing(item);
                // ExecuteDone reads _chosenOutcome, and _finalSelectionDone keeps voting disabled.
                election._chosenOutcome = winner;
                item._finalSelectionDone = true;
                item.CanEndDecision = false;
                item.TitleText = roundPresentation.GetBallotTitle(item);
                item.OnKingdomDecisionConcluded(election._decision, winner, isPlayerInvolved: true);
                return true;
            }
        }

        public bool TryGetPending(out KingdomDecision decision) => results.TryGetPending(out decision);
        public bool TryShowPending(DecisionItemBaseVM item) => results.TryShowPending(item.KingdomDecisionMaker._decision, item);
        public bool IsShowing(DecisionItemBaseVM item) => results.IsShowing(item);
        public void StopShowing(DecisionItemBaseVM item) => results.StopShowing(item);
        public void Reset() => results.Reset();
    }

    /// <summary>Tracks pending fief results and the ballots showing them.</summary>
    internal sealed class SettlementDecisionResultQueue<TItem>
    {
        private readonly Queue<(KingdomDecision Decision, Func<bool> IsEligible, Func<TItem, bool> Show)> pending = new();
        private readonly HashSet<TItem> showing = new();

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

        public void MarkShowing(TItem item) => showing.Add(item);
        public bool IsShowing(TItem item) => showing.Contains(item);
        public void StopShowing(TItem item) => showing.Remove(item);

        public void Reset()
        {
            pending.Clear();
            showing.Clear();
        }
    }
}
