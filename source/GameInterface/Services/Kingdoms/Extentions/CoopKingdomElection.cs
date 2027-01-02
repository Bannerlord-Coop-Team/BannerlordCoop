using Common;
using GameInterface.Services.Clans.Extensions;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.Kingdoms.Extentions
{
    public class CoopKingdomElection : KingdomElection
    {
        private float? randomFloat;

        // AI rulers pay vanilla's price (null). Player rulers start at zero until they confirm an override price.
        private int? OverrideCostLimit { get; set; }

        public static readonly HashSet<KingdomDecision> _opponentProposedAllianceDecisions = new();
        public float RandomFloat
        {
            get
            {
                if (!randomFloat.HasValue)
                {
                    randomFloat = MBRandom.RandomFloat;
                }
                return randomFloat.Value;
            }
        }

        public CoopKingdomElection(KingdomDecision decision, float? randomFloat = null) : base(decision)
        {
            this.randomFloat = randomFloat;
            ClearRulerChoice();
        }

        internal void ChangeChooser(Clan chooser)
        {
            _chooser = chooser;
            // A new ruler's earlier support vote never authorized an override.
            ClearRulerChoice();
        }

        internal void ClearRulerChoice()
        {
            _chosenOutcome = null;
            OverrideCostLimit = _chooser.IsPlayerClan() ? 0 : null;
        }

        internal void AuthorizeOverride(Supporter.SupportWeights weight)
        {
            // A support ballot sent before succession can arrive after the clan becomes ruler.
            if (weight != Supporter.SupportWeights.Choose || _chosenOutcome == null)
            {
                OverrideCostLimit = 0;
                return;
            }

            DetermineOfficialSupport();
            var popular = TaleWorlds.Core.Extensions.MaxBy(_possibleOutcomes, outcome => outcome.TotalSupportPoints);
            OverrideCostLimit = GetInfluenceRequiredToOverrideDecision(popular, _chosenOutcome);
        }

        internal int LimitOverrideCost(int finalCost)
        {
            return OverrideCostLimit is int limit
                ? LimitOverrideCost(finalCost, limit, _chooser.Influence)
                : finalCost;
        }

        internal static int LimitOverrideCost(int finalCost, int confirmedCost, float influence)
        {
            int available = System.Math.Max(0, (int)influence);
            return System.Math.Min(finalCost, System.Math.Min(confirmedCost, available));
        }

        public void StartElectionCoop()
        {
            this.SetupPlayerVoteElection();
            if (this._decision.ShouldBeCancelled())
            {
                return;
            }
            if (!this.IsPlayerSupporter || this._ignorePlayerSupport)
            {
                this.ReadyToAiChooseCoop();
                return;
            }
            if (this._decision.IsSingleClanDecision())
            {
                this._chosenOutcome = this._possibleOutcomes.FirstOrDefault((DecisionOutcome t) => t.SponsorClan != null && t.SponsorClan == Clan.PlayerClan);
                Supporter supporter = new Supporter(Clan.PlayerClan);
                supporter.SupportWeight = Supporter.SupportWeights.FullyPush;
                this._chosenOutcome.AddSupport(supporter);
            }
        }

        /// <summary>
        /// Like native <see cref="KingdomElection.StartElectionWithoutPlayer"/>: the AI picks and applies the outcome
        /// even when a player clan supports the decision.
        /// </summary>
        public void StartElectionWithoutPlayerCoop()
        {
            this._ignorePlayerSupport = true;
            this.StartElectionCoop();
        }

        public void SetupPlayerVoteElection()
        {
            this.Setup();
            this.DetermineSupport(this._possibleOutcomes, false);
            this._decision.DetermineSponsors(this._possibleOutcomes);
            this.UpdateSupport(this._possibleOutcomes);
            if (this._decision.ShouldBeCancelled())
            {
                this.IsCancelled = true;
            }
        }

        public DecisionOutcome ResolveWithCurrentVotes()
        {
            DecisionOutcome chosenOutcome = this.ChooseOutcomeWithCurrentVotes();
            this.ApplyChosenOutcomeCoop();
            return chosenOutcome;
        }

        public DecisionOutcome ChooseOutcomeWithCurrentVotes()
        {
            this.DetermineOfficialSupport();
            if (this._chosenOutcome == null)
            {
                this._chosenOutcome = this.GetAiChoiceCoop(this._possibleOutcomes);
            }
            return this._chosenOutcome;
        }

        /// <summary>
        /// Makes the given outcome the election's choice, as a ruler's pick would.
        /// </summary>
        public DecisionOutcome ChooseOutcome(DecisionOutcome outcome)
        {
            this.DetermineOfficialSupport();
            this._chosenOutcome = outcome;
            return outcome;
        }

        public void ApplyChosenOutcomeCoop()
        {
            // Peace offers already use synchronized decisions; native's prompt reads the local player clan.
            if (this._decision is MakePeaceKingdomDecision || this._decision.OnShowDecision() || IsPendingPlayerAllianceOffer(this._decision))
            {
                this.ApplyChosenOutcome();
            }
        }

        private void ReadyToAiChooseCoop()
        {
            this._chosenOutcome = this.GetAiChoiceCoop(this._possibleOutcomes);
            if (TryRedirectPlayerPeaceOffer(this._decision, this._chosenOutcome) || TryRedirectPlayerAllianceOffer(this._decision, this._chosenOutcome) || TryRedirectPlayerProposeCallToWarAgreementOffer(this._decision, this._chosenOutcome))
            {
                return;
            }
            if (this._decision is MakePeaceKingdomDecision || this._decision.OnShowDecision())
            {
                this.ApplyChosenOutcome();
            }
        }

        /// <summary>
        /// An NPC kingdom deciding that it wants peace is only an offer when the opposing
        /// kingdom contains a player clan. Mirror that offer into the player's kingdom so
        /// the existing synchronized kingdom vote decides whether peace is accepted.
        /// </summary>
        internal static bool TryRedirectPlayerPeaceOffer(KingdomDecision decision, DecisionOutcome chosenOutcome)
        {
            if (decision is not MakePeaceKingdomDecision peaceDecision
                || peaceDecision._isProposedByOpponent
                || peaceDecision.FactionToMakePeaceWith is not Kingdom playerKingdom
                || !playerKingdom.IsPlayerKingdom())
            {
                return false;
            }

            // Consume the original NPC decision on every instance. Only the authoritative
            // server authors the target-side offer that is then replicated to clients.
            if (chosenOutcome is not MakePeaceKingdomDecision.MakePeaceDecisionOutcome { ShouldPeaceBeDeclared: true }
                || !ModInformation.IsServer)
            {
                return true;
            }

            Kingdom proposingKingdom = peaceDecision.Kingdom;
            if (HasPendingPlayerPeaceOffer(playerKingdom, proposingKingdom) || playerKingdom.RulingClan == null)
            {
                return true;
            }

            var playerDecision = new MakePeaceKingdomDecision(
                playerKingdom.RulingClan,
                proposingKingdom,
                -peaceDecision.DailyTributeToBePaid,
                peaceDecision.DailyTributeDurationInDays,
                applyResults: true,
                isProposedByOpponent: true);

            AddRedirectedOffer(playerKingdom, playerDecision, peaceDecision.ProposerClan);
            return true;
        }

        // One open offer per proposing kingdom, so a repeated NPC peace vote doesn't stack offers on the player kingdom.
        internal static bool HasPendingPlayerPeaceOffer(Kingdom playerKingdom, Kingdom proposingKingdom)
        {
            return playerKingdom.UnresolvedDecisions
                .OfType<MakePeaceKingdomDecision>()
                .Any(existing => existing._isProposedByOpponent
                                 && existing.FactionToMakePeaceWith == proposingKingdom);
        }

        internal static bool IsPendingPlayerPeaceOffer(KingdomDecision decision)
        {
            return decision is MakePeaceKingdomDecision { _isProposedByOpponent: true }
                   && decision.Kingdom?.Clans.Any(clan => clan.IsPlayerClan()) == true;
        }

        internal static bool IsPendingPlayerAllianceOffer(KingdomDecision decision)
        {
            return decision is StartAllianceDecision 
                    && _opponentProposedAllianceDecisions.Contains(decision) 
                    && decision.Kingdom?.Clans.Any(clan => clan.IsPlayerClan()) == true;
        }

        internal static bool TryRedirectPlayerAllianceOffer(KingdomDecision decision, DecisionOutcome chosenOutcome)
        {
            if (decision is not StartAllianceDecision allianceDecision
                || _opponentProposedAllianceDecisions.Contains(allianceDecision)
                || allianceDecision.KingdomToStartAllianceWith is not Kingdom playerKingdom
                || !playerKingdom.IsPlayerKingdom())
            {
                return false;
            }
            // Consume the original NPC decision on every instance. Only the authoritative
            // server authors the target-side offer that is then replicated to clients.
            if (chosenOutcome is not StartAllianceDecision.StartAllianceDecisionOutcome { ShouldAllianceBeStarted: true }
                || ModInformation.IsClient)
            {
                return true;
            }
            Kingdom proposingKingdom = allianceDecision.Kingdom;
            bool offerAlreadyPending = playerKingdom.UnresolvedDecisions
                .OfType<StartAllianceDecision>()
                .Any(existing => existing.KingdomToStartAllianceWith == proposingKingdom
                && _opponentProposedAllianceDecisions.Contains(existing));

            if (offerAlreadyPending || playerKingdom.RulingClan == null)
            {
                return true;
            }

            var playerDecision = new StartAllianceDecision(playerKingdom.RulingClan, proposingKingdom);
            // AddDecision can resolve the offer at once, and the redirect check above reads this set,
            // so add it first. Drop it unless it is still pending, whether refused or already resolved.
            _opponentProposedAllianceDecisions.Add(playerDecision);
            AddRedirectedOffer(playerKingdom, playerDecision, allianceDecision.ProposerClan);
            if (!playerKingdom.UnresolvedDecisions.Contains(playerDecision))
            {
                _opponentProposedAllianceDecisions.Remove(playerDecision);
            }

            return true;
        }

        internal static bool IsPlayerTargetedCallToWarProposal(KingdomDecision decision)
        {
            return decision is ProposeCallToWarAgreementDecision { CalledKingdom: Kingdom calledKingdom }
                   && calledKingdom.IsPlayerKingdom();
        }

        internal static bool TryRedirectPlayerProposeCallToWarAgreementOffer(KingdomDecision decision, DecisionOutcome chosenOutcome)
        {
            if (decision is not ProposeCallToWarAgreementDecision callToWarDecision
                || callToWarDecision.CalledKingdom is not Kingdom playerKingdom
                || !playerKingdom.IsPlayerKingdom())
            {
                return false;
            }
            // Consume the original NPC decision on every instance. Only the authoritative
            // server authors the target-side offer that is then replicated to clients.
            if (chosenOutcome is not ProposeCallToWarAgreementDecision.ProposeCallToWarAgreementDecisionOutcome { ShouldCallToWar : true}
                || ModInformation.IsClient)
            {
                return true;
            }
            Kingdom proposingKingdom = callToWarDecision.Kingdom;
            bool offerAlreadyPending = playerKingdom.UnresolvedDecisions
                .OfType<AcceptCallToWarAgreementDecision>()
                .Any(existing => existing.CallingKingdom == proposingKingdom && existing.KingdomToCallToWarAgainst == callToWarDecision.KingdomToCallToWarAgainst);

            if (offerAlreadyPending || playerKingdom.RulingClan == null)
            {
                return true;
            }

            var playerDecision = new AcceptCallToWarAgreementDecision(playerKingdom.RulingClan, proposingKingdom, callToWarDecision.KingdomToCallToWarAgainst);
            AddRedirectedOffer(playerKingdom, playerDecision, callToWarDecision.ProposerClan);

            return true;
        }

        private static void AddRedirectedOffer(Kingdom playerKingdom, KingdomDecision offer, Clan originalProposer)
        {
            if (!ContainerProvider.TryResolve(out IRedirectedOfferProposerScope proposerScope))
            {
                playerKingdom.AddDecision(offer, ignoreInfluenceCost: true);
                return;
            }

            using (proposerScope.Enter(offer, originalProposer))
            {
                playerKingdom.AddDecision(offer, ignoreInfluenceCost: true);
            }
        }

        public DecisionOutcome GetAiChoiceCoop(MBReadOnlyList<DecisionOutcome> possibleOutcomes)
        {
            this.DetermineOfficialSupport();
            DecisionOutcome decisionOutcome = possibleOutcomes.MaxBy((DecisionOutcome t) => t.TotalSupportPoints);
            DecisionOutcome result = decisionOutcome;
            if (this._decision.IsKingsVoteAllowed)
            {
                DecisionOutcome decisionOutcome2 = possibleOutcomes.MaxBy((DecisionOutcome t) => this._decision.DetermineSupport(this._chooser, t));
                float num = this._decision.DetermineSupport(this._chooser, decisionOutcome2);
                float num2 = this._decision.DetermineSupport(this._chooser, decisionOutcome);
                float num3 = num - num2;
                num3 = MathF.Min(num3, this._chooser.Influence);
                if (num3 > 10f)
                {
                    float num4 = 300f + (float)this.GetInfluenceRequiredToOverrideDecision(decisionOutcome, decisionOutcome2);
                    if (num3 > num4)
                    {
                        float num5 = num4 / num3;
                        if (RandomFloat > num5)
                        {
                            result = decisionOutcome2;
                        }
                    }
                }
            }
            return result;
        }
    }
}
