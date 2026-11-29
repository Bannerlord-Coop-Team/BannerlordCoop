using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Services.Villages.Messages;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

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

        if (ClientVillageHostileActionTracker.TryGetOpenForceAction(out var mapEvent))
        {
            HandleActiveForceAction(mapEvent);
            return false;
        }

        // Wait for server finalization when a winner is already set on the unfinalized map event.
        if (mapEvent != null && !mapEvent.IsFinalized)
        {
            Logger.Debug(
                "Ignoring force-action Continue while battle {MapEventId} is already concluding ({BattleState})",
                mapEvent.StringId,
                mapEvent.BattleState);
            return false;
        }

        CloseLocalForceActionMenu();
        return false;
    }

    private static void HandleActiveForceAction(MapEvent mapEvent)
    {
        if (!ContainerProvider.TryResolve<IVillageHostileActionInterface>(out var hostileActions))
        {
            Logger.Debug("Ignoring force-action Continue for {MapEventId}: hostile action interface unavailable", mapEvent.StringId);
            return;
        }

        var decision = hostileActions.EvaluateUndefendedForceActionConclusion(mapEvent, PartyBase.MainParty);
        if (decision == ForceActionConclusionDecision.ReturnToEncounter)
        {
            if (ContainerProvider.TryResolve<IClientVillageHostileActionTracker>(out var tracker))
                tracker.SwitchToEncounterFromRefusedForceAction(mapEvent);
            else
                Logger.Debug("Ignoring force-action encounter return for {MapEventId}: client tracker unavailable", mapEvent.StringId);
            return;
        }

        if (decision == ForceActionConclusionDecision.Conclude)
        {
            MessageBroker.Instance.Publish(mapEvent, new ForceActionConclusionAttempted(mapEvent));
            return;
        }

        Logger.Debug("Ignoring force-action Continue for {MapEventId}: decision={Decision}", mapEvent.StringId, decision);
    }

    private static void CloseLocalForceActionMenu()
    {
        var encounter = PlayerEncounter.Current;
        if (encounter == null)
        {
            GameMenu.ExitToLast();
            return;
        }

        encounter.ForceSupplies = false;
        encounter.ForceVolunteers = false;

        if (MobileParty.MainParty.CurrentSettlement?.IsVillage == true)
        {
            GameMenu.SwitchToMenu("village");
            return;
        }

        PlayerEncounter.Finish(true);
    }
}