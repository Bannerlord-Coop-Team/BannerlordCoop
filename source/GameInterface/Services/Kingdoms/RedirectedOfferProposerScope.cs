using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Election;

namespace GameInterface.Services.Kingdoms;

/// <summary>
/// Carries who made a decision into <see cref="Kingdom.AddDecision"/> when the server re-adds it as an offer to a player
/// kingdom, since the offer's <see cref="KingdomDecision.ProposerClan"/> is that kingdom's own ruling clan.
/// </summary>
public interface IRedirectedOfferProposerScope
{
    /// <summary>Judges <paramref name="offer"/> by <paramref name="originalProposer"/> until the scope is disposed.</summary>
    IDisposable Enter(KingdomDecision offer, Clan originalProposer);

    /// <summary>The original proposer inside a scope for <paramref name="decision"/>, otherwise its <see cref="KingdomDecision.ProposerClan"/>.</summary>
    Clan GetProposer(KingdomDecision decision);
}

/// <inheritdoc cref="IRedirectedOfferProposerScope"/>
public class RedirectedOfferProposerScope : IRedirectedOfferProposerScope
{
    private KingdomDecision offer;
    private Clan originalProposer;

    public IDisposable Enter(KingdomDecision offer, Clan originalProposer)
    {
        var scope = new Scope(this, this.offer, this.originalProposer);
        this.offer = offer;
        this.originalProposer = originalProposer;
        return scope;
    }

    public Clan GetProposer(KingdomDecision decision)
    {
        return decision != null && decision == offer ? originalProposer : decision?.ProposerClan;
    }

    private sealed class Scope : IDisposable
    {
        private readonly RedirectedOfferProposerScope owner;
        private readonly KingdomDecision previousOffer;
        private readonly Clan previousProposer;

        public Scope(RedirectedOfferProposerScope owner, KingdomDecision previousOffer, Clan previousProposer)
        {
            this.owner = owner;
            this.previousOffer = previousOffer;
            this.previousProposer = previousProposer;
        }

        public void Dispose()
        {
            owner.offer = previousOffer;
            owner.originalProposer = previousProposer;
        }
    }
}
