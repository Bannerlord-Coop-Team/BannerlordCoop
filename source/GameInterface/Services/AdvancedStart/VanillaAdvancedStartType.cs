using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using StartOptionIds = TaleWorlds.CampaignSystem.AdvancedStartOptions.DefaultAdvancedStartOptions;
using VanillaStart = GameInterface.Services.AdvancedStart.AdvancedStartType<
    TaleWorlds.CampaignSystem.CampaignBehaviors.CampaignAdvancedStartingPlayerOptionsCampaignBehavior>;

namespace GameInterface.Services.AdvancedStart;

/// <summary>Vanilla's start types, run through its own start behavior.</summary>
internal static class VanillaAdvancedStartType
{
    internal static readonly IAdvancedStartType[] All =
    {
        new VanillaStart(StartOptionIds.StartTypeOutlawId, changesWorld: false, needsKingdom: false,
            config => config?.Outlaw, (behavior, _) => behavior.StartGameAsOutlaw()),
        new VanillaStart(StartOptionIds.StartTypeBeggarId, changesWorld: false, needsKingdom: false,
            config => config?.Beggar, (behavior, _) => behavior.StartGameAsBeggar()),
        new VanillaStart(StartOptionIds.StartTypeTraderId, changesWorld: true, needsKingdom: false,
            config => config?.Trader, (behavior, _) => behavior.StartGameAsTrader(), needsFreeWanderer: true),
        new VanillaStart(StartOptionIds.StartTypeMercenaryId, changesWorld: true, needsKingdom: true,
            config => config?.Mercenary, (behavior, kingdomId) => RunKingdomStart(() => behavior.StartGameAsMercenary(kingdomId))),
        new VanillaStart(StartOptionIds.StartTypeVassalId, changesWorld: true, needsKingdom: true,
            config => config?.Vassal, (behavior, kingdomId) => RunKingdomStart(() => behavior.StartGameAsVassal(kingdomId))),
        new VanillaStart(StartOptionIds.StartTypeKingId, changesWorld: true, needsKingdom: true,
            config => config?.King, (behavior, kingdomId) => RunKingdomStart(() => behavior.StartGameAsRuler(kingdomId))),
    };

    // Vanilla's kingdom starts set the clan's kingdom directly, which fires no kingdom change event, so other clients'
    // nameplates would never pick up the clan's new banner colours. The event replicates to them.
    private static void RunKingdomStart(Action start)
    {
        var clan = Clan.PlayerClan;
        var oldKingdom = clan.Kingdom;
        try
        {
            start();
        }
        finally
        {
            // A start that threw partway keeps the kingdom it already joined.
            if (clan.Kingdom != oldKingdom)
            {
                var detail = clan.IsUnderMercenaryService
                    ? ChangeKingdomAction.ChangeKingdomActionDetail.JoinAsMercenary
                    : ChangeKingdomAction.ChangeKingdomActionDetail.JoinKingdom;
                CampaignEventDispatcher.Instance.OnClanChangedKingdom(clan, oldKingdom, clan.Kingdom, detail, showNotification: false);
            }
        }
    }
}
