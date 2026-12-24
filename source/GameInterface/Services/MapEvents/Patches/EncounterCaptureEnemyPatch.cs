using Common.Logging;
using Common.Messaging;
using GameInterface.Policies;
using GameInterface.Services.MapEvents.Extensions;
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

        var mapEvent = PlayerEncounter.Battle;
        if (!mapEvent.IsOpen())
        {
            Logger.Debug("Ignoring capture the enemy because battle {MapEventId} is not open ({BattleState})",
                mapEvent?.StringId, mapEvent?.BattleState);
            return false;
        }

        MessageBroker.Instance.Publish(mapEvent, new CaptureEnemyAttempted(mapEvent));
        return false;
    }
}
