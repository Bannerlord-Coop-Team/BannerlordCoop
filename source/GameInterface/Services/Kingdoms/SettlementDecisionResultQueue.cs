using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.ViewModelCollection.KingdomManagement.Decisions.ItemTypes;

namespace GameInterface.Services.Kingdoms
{
    /// <summary>Tracks pending fief results.</summary>
    internal sealed class SettlementDecisionResultQueue
    {
        private readonly Queue<(KingdomDecision Decision, Func<bool> IsEligible, Func<DecisionItemBaseVM, bool> Show)> pending = new();

        public void Enqueue(KingdomDecision decision, Func<bool> isEligible, Func<DecisionItemBaseVM, bool> show)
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

        public bool TryShowPending(KingdomDecision decision, DecisionItemBaseVM item)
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
