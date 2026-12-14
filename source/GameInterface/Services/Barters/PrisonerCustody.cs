using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Barters;

internal interface IPrisonerCustody
{
    /// <summary>A talk with a prisoner the requester's party holds has nothing to lock; custody is the authority.</summary>
    bool IsHeldByRequester(string captorId, PartyBase requesterParty, Hero targetHero);
}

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
