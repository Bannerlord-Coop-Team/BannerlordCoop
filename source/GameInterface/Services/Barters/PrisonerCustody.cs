using GameInterface.Services.ObjectManager;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.Barters;

internal static class PrisonerCustody
{
    /// <summary>A talk with a prisoner the requester's party holds has nothing to lock; custody is the authority.</summary>
    public static bool IsHeldByRequester(IObjectManager objectManager, string captorId, PartyBase requesterParty, Hero targetHero) =>
        objectManager.TryGetObject(captorId, out PartyBase captor) &&
        captor == requesterParty &&
        targetHero.IsPrisoner &&
        targetHero.PartyBelongedToAsPrisoner == captor;
}
