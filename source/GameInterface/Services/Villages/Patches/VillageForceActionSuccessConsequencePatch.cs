using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.Villages.Messages;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;

namespace GameInterface.Services.Villages.Patches;

// Vanilla's Continue consequence grants rewards and finalizes locally; in co-op the server validates
// the undefended state and applies force-action outcomes when the map event finalizes.
[HarmonyPatch(typeof(VillageHostileActionCampaignBehavior))]
internal class VillageForceActionSuccessConsequencePatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<VillageForceActionSuccessConsequencePatch>();

    [HarmonyPatch(nameof(VillageHostileActionCampaignBehavior.village_force_supplies_ended_successfully_on_consequence))]
    [HarmonyPrefix]
    private static bool ForceSuppliesPrefix() => HandleContinue();

    [HarmonyPatch(nameof(VillageHostileActionCampaignBehavior.village_force_volunteers_ended_successfully_on_consequence))]
    [HarmonyPrefix]
    private static bool ForceVolunteersPrefix() => HandleContinue();

    private static bool HandleContinue()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        var mapEvent = PlayerEncounter.Battle;
        if (mapEvent.IsOpen())
        {
            MessageBroker.Instance.Publish(mapEvent, new ForceActionConclusionAttempted(mapEvent));
            return false;
        }

        // Wait for server finalization when a winner is already set on the unfinalized map event.
        if (mapEvent != null && !mapEvent.IsFinalized)
        {
            Logger.Debug(
                "Ignoring force-action Continue while battle {MapEventId} is already concluding ({BattleState})",
                mapEvent.StringId,
                mapEvent.BattleState);
        }

        return false;
    }
}