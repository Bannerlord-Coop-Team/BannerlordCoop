using Common.Logging;
using GameInterface.Services.Barters.Messages;
using GameInterface.Services.ObjectManager;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.BarterSystem;

namespace GameInterface.Services.Barters;

internal interface IBarterConversationContextResolver
{
    bool TryGetConversationContext(BarterData barterData, out PeaceConversationContext context, out string contextId);
}

internal sealed class BarterConversationContextResolver : IBarterConversationContextResolver
{
    private static readonly ILogger Logger = LogManager.GetLogger<BarterConversationContextResolver>();

    private readonly IObjectManager objectManager;

    public BarterConversationContextResolver(IObjectManager objectManager)
    {
        this.objectManager = objectManager;
    }

    public bool TryGetConversationContext(
        BarterData barterData, out PeaceConversationContext context, out string contextId)
    {
        // First, because vanilla opens the prisoner barter with no OtherParty, and a party screen talk
        // sets no location, so no branch below would match it.
        var otherHero = barterData.OtherHero;
        var captor = otherHero?.PartyBelongedToAsPrisoner;
        if (otherHero?.IsPrisoner == true &&
            captor != null &&
            captor == barterData.OffererParty &&
            objectManager.TryGetId(captor, out contextId))
        {
            context = PeaceConversationContext.PlayerPartyPrisoner;
            return true;
        }

        var location = CampaignMission.Current?.Location;
        if (location != null && objectManager.TryGetId(location, out contextId))
        {
            context = PeaceConversationContext.Location;
            return true;
        }

        // Settlement BEFORE map party, and the order matters. A lord's party stays IsActive while the
        // lord is inside a settlement - IsActive is only cleared by RemoveParty, captivity and load -
        // so checking the map party first classifies every settlement-menu barter as MapParty. The
        // server then demands a conversation hold that a settlement menu never acquires, and rejects
        // the barter. This cannot steal an ordinary map conversation, because it requires BOTH sides
        // to be inside the SAME settlement, and a party talking on the map has no CurrentSettlement.
        var settlement = barterData.OffererParty?.MobileParty?.CurrentSettlement;
        if (settlement != null &&
            otherHero?.CurrentSettlement == settlement &&
            objectManager.TryGetId(settlement, out contextId))
        {
            context = PeaceConversationContext.Settlement;
            return true;
        }

        if (barterData.OtherParty?.MobileParty?.IsActive == true && objectManager.TryGetId(barterData.OtherParty, out contextId))
        {
            context = PeaceConversationContext.MapParty;
            return true;
        }

        Logger.Warning(
            "Barter conversation context unresolved: prisoner={IsPrisoner} captor={Captor} offererParty={OffererParty} " +
            "otherParty={OtherParty} settlement={Settlement} targetSettlement={TargetSettlement} location={Location}",
            otherHero?.IsPrisoner,
            captor?.Id,
            barterData.OffererParty?.Id,
            barterData.OtherParty?.Id,
            settlement?.StringId,
            otherHero?.CurrentSettlement?.StringId,
            location?.StringId);

        context = default;
        contextId = null;
        return false;
    }
}
