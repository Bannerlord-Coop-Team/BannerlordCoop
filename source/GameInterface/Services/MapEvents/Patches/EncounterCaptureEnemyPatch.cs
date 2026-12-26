using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MapEvents.Messages;
using HarmonyLib;
using Helpers;
using Serilog;
using TaleWorlds.CampaignSystem.Encounters;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>Routes "Capture the enemy." through the server, which alone decides a battle.</summary>
[HarmonyPatch(typeof(MenuHelper))]
internal class EncounterCaptureEnemyPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<EncounterCaptureEnemyPatch>();

    [HarmonyPatch(nameof(MenuHelper.EncounterCaptureTheEnemyOnConsequence))]
    [HarmonyPrefix]
    private static bool EncounterCaptureTheEnemyOnConsequencePrefix()
    {
        if (CallOriginalPolicy.IsOriginalAllowed()) return true;

        // A winner who waits for the server's results already has the victory here, but not on the server. If everyone else
        // left the mission without a result, this click is what ends the battle.
        var mapEvent = PlayerEncounter.Battle;
        if (mapEvent == null || mapEvent.IsFinalized)
        {
            Logger.Debug("Ignoring capture the enemy because battle {MapEventId} is over", mapEvent?.StringId);
            return false;
        }

        MessageBroker.Instance.Publish(mapEvent, new CaptureEnemyAttempted(mapEvent));
        return false;
    }
}
