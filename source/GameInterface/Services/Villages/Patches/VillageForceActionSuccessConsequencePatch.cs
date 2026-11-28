using Common;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.Villages.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Services.Villages.Messages;
using HarmonyLib;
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
    [HarmonyPatch(nameof(VillageHostileActionCampaignBehavior.village_force_supplies_ended_successfully_on_consequence))]
    [HarmonyPrefix]
    private static bool ForceSuppliesPrefix() => HandleContinue();

    [HarmonyPatch(nameof(VillageHostileActionCampaignBehavior.village_force_volunteers_ended_successfully_on_consequence))]
    [HarmonyPrefix]
    private static bool ForceVolunteersPrefix() => HandleContinue();

    private static bool HandleContinue()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;
        if (ModInformation.IsServer) return true;

        var mapEvent = PlayerEncounter.Battle ?? MapEvent.PlayerMapEvent;
        if (mapEvent != null && !mapEvent.IsFinalized)
        {
            HandleActiveForceAction(mapEvent);
            return false;
        }

        CloseLocalForceActionMenu();
        return false;
    }

    private static void HandleActiveForceAction(MapEvent mapEvent)
    {
        if (!ContainerProvider.TryResolve<IVillageHostileActionInterface>(out var hostileActions))
            return;

        var decision = hostileActions.EvaluateUndefendedForceActionConclusion(mapEvent, PartyBase.MainParty);
        if (decision == ForceActionConclusionDecision.ReturnToEncounter)
        {
            hostileActions.SwitchToEncounterFromRefusedForceAction(mapEvent);
            return;
        }

        if (decision == ForceActionConclusionDecision.Conclude)
            MessageBroker.Instance.Publish(mapEvent, new ForceActionConclusionAttempted(mapEvent));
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