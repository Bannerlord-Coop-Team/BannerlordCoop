using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Barters;

internal interface IPrisonerCustody
{
    /// <summary>True when <paramref name="captorId"/> is <paramref name="requesterParty"/> and that party still holds <paramref name="targetHero"/>.</summary>
    bool IsHeldByRequester(string captorId, PartyBase requesterParty, Hero targetHero);
}

/// <summary>A talk with a prisoner the requester's party holds has nothing to lock, so custody is the authority.</summary>
internal sealed class PrisonerCustody : IPrisonerCustody
{
    private readonly IObjectManager objectManager;

    public PrisonerCustody(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public bool IsHeldByRequester(string captorId, PartyBase requesterParty, Hero targetHero) =>
        objectManager.TryGetObject(captorId, out PartyBase captor) &&
        captor == requesterParty &&
        targetHero.IsPrisoner &&
        targetHero.PartyBelongedToAsPrisoner == captor;
}
