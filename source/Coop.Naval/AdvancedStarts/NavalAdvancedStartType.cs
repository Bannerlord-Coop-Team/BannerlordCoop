using GameInterface.Services.AdvancedStart;
using StartOptionIds = TaleWorlds.CampaignSystem.AdvancedStartOptions.DefaultAdvancedStartOptions;
using NavalStart = GameInterface.Services.AdvancedStart.AdvancedStartType<
    NavalDLC.CampaignBehaviors.NavalAdvancedStartingPlayerOptionsCampaignBehavior>;

namespace Coop.Naval.AdvancedStarts;

/// <summary>War Sails' start types, run through its own start behavior.</summary>
internal static class NavalAdvancedStartType
{
    internal static readonly IAdvancedStartType[] All =
    {
        new NavalStart(StartOptionIds.StartTypeFleetAdmiralId, changesWorld: true, needsKingdom: true,
            config => config?.FleetAdmiral, (behavior, kingdomId) => behavior.StartGameAsFleetAdmiral(kingdomId)),
        new NavalStart(StartOptionIds.StartTypeMerchantVenturerId, changesWorld: true, needsKingdom: false,
            config => config?.MerchantVenturer, (behavior, _) => behavior.StartGameAsMerchantVenturer(), needsFreeWanderer: true),
    };
}
