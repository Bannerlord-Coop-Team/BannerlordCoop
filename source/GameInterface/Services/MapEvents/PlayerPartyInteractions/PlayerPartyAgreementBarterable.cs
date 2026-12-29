using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem.Barterables;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core.ImageIdentifiers;

namespace GameInterface.Services.MapEvents.PlayerPartyInteractions;

/// <summary>
/// An agreement between two player parties that both sides offer, applied by the trade outcome instead of the barter
/// </summary>
internal abstract class PlayerPartyAgreementBarterable : Barterable
{
    private readonly Hero otherHero;
    private readonly PartyBase otherParty;

    public override int MaxAmount => 1;

    protected PlayerPartyAgreementBarterable(
        Hero ownerHero,
        Hero otherHero,
        PartyBase ownerParty,
        PartyBase otherParty) : base(ownerHero, ownerParty)
    {
        this.otherHero = otherHero;
        this.otherParty = otherParty;
    }

    public override void Apply()
    {
    }

    public override int GetUnitValueForFaction(IFaction faction)
    {
        if (faction == otherHero?.MapFaction || faction == otherParty?.MapFaction)
            return 1;

        return -1;
    }

    public override ImageIdentifier GetVisualIdentifier()
        => null;
}
