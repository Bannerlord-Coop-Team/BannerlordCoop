using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using Helpers;
using Serilog;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.Localization;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>Routes "Capture the enemy." through the server, which alone decides a battle.</summary>
[HarmonyPatch]
internal class EncounterCaptureEnemyPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<EncounterCaptureEnemyPatch>();
    private static readonly TextObject BattleEndingText = new("{=str_coop_encounter_battle_ending}Waiting for the server to end the battle.");

    [HarmonyPatch(typeof(MenuHelper), nameof(MenuHelper.EncounterCaptureTheEnemyOnConsequence))]
    [HarmonyPrefix]
    private static bool EncounterCaptureTheEnemyOnConsequencePrefix()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        var mapEvent = PlayerEncounter.Battle;
        if (mapEvent == null || mapEvent.IsFinalized)
        {
            Logger.Debug("Ignoring capture the enemy because battle {MapEventId} is over", mapEvent?.StringId);
            return false;
        }

        MessageBroker.Instance.Publish(mapEvent, new CaptureEnemyAttempted(mapEvent));
        return false;
    }

    /// <summary>
    /// Holds every menu option until the server has answered the click. A player who leaves in between closes the encounter
    /// that is about to get the prisoners and the loot.
    /// </summary>
    [HarmonyPatch(typeof(GameMenuOption), nameof(GameMenuOption.RunConsequence))]
    [HarmonyPrefix]
    private static bool RunConsequencePrefix()
    {
        var encounter = PlayerEncounter.Current;
        if (encounter == null) return true;
        if (!ContainerProvider.TryResolve<ICaptureEnemyTracker>(out var tracker) || !tracker.IsWaiting(encounter)) return true;

        MessageBroker.Instance.Publish(encounter, new ShowLocalizedInformation(BattleEndingText));
        return false;
    }
}
