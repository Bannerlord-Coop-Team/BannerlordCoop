using GameInterface.Services.ObjectManager;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;

namespace GameInterface.Services.Kingdoms
{
    public interface ISettlementDecisionResultPresentation
    {
        bool TryGetWinner(DecisionItemBaseVM item, string outcomeKey, out DecisionOutcome winner);
        void Show(DecisionItemBaseVM item, DecisionOutcome winner);
        void Queue(
            KingdomDecision decision,
            string outcomeKey,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyQueuedOutcomes,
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
        private readonly HashSet<DecisionItemBaseVM> showing = new();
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

        public bool TryGetWinner(DecisionItemBaseVM item, string outcomeKey, out DecisionOutcome winner)
        {
            // Vanilla marks the winner by reference to an option on this ballot.
            return outcomeResolver.TryGetOutcomeByKey(outcomeKey, item.KingdomDecisionMaker, objectManager, out winner);
        }

        public void Show(DecisionItemBaseVM item, DecisionOutcome winner)
        {
            showing.Add(item);
            // ExecuteDone reads _chosenOutcome, and _finalSelectionDone keeps voting disabled.
            KingdomElection election = item.KingdomDecisionMaker;
            election._chosenOutcome = winner;
            item._finalSelectionDone = true;
            item.CanEndDecision = false;
            item.TitleText = roundPresentation.GetBallotTitle(item);
            item.OnKingdomDecisionConcluded(election._decision, winner, isPlayerInvolved: true);
        }

        public void Queue(
            KingdomDecision decision,
            string outcomeKey,
            Func<bool> isEligible,
            Action<DecisionItemBaseVM> applyQueuedOutcomes,
            Action onMissingWinner)
        {
            // The decision can leave the vote manager before the player opens the result.
            results.Enqueue(decision, isEligible, item =>
            {
                applyQueuedOutcomes(item);
                if (!TryGetWinner(item, outcomeKey, out DecisionOutcome winner))
                {
                    onMissingWinner();
                    return false;
                }

                Show(item, winner);
                return true;
            });
        }

        public bool TryGetPending(out KingdomDecision decision) => results.TryGetPending(out decision);
        public bool TryShowPending(DecisionItemBaseVM item) => results.TryShowPending(item.KingdomDecisionMaker._decision, item);
        public bool IsShowing(DecisionItemBaseVM item) => showing.Contains(item);
        public void StopShowing(DecisionItemBaseVM item) => showing.Remove(item);

        public void Reset()
        {
            results.Reset();
            showing.Clear();
        }
    }

    /// <summary>Tracks pending fief results.</summary>
    internal sealed class SettlementDecisionResultQueue<TItem>
    {
        private readonly Queue<(KingdomDecision Decision, Func<bool> IsEligible, Func<TItem, bool> Show)> pending = new();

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

        public void Reset() => pending.Clear();
    }
}
