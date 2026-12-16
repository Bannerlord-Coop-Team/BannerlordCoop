using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// Vanilla hands <see cref="Agent.AfterStoppedUsingMissionObject"/> a null machine for a siege crew member outside the
/// machine's detachment but still asks it to defend, and defending with no machine crashes the mission tick (#5171).
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.AfterStoppedUsingMissionObject))]
[HarmonyPatchCategory(MissionModule.PilotSeatPatchCategory)]
internal class DetachedCrewDefendPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<DetachedCrewDefendPatch>();

    // Drops the defend request when there is no machine to defend for, as vanilla already does for auto-attach.
    private static void Prefix(Agent __instance, UsableMachine usableMachine, UsableMissionObject usedObject,
        UsableMissionObject movingToOrDefendingObject, ref Agent.StopUsingGameObjectFlags flags)
    {
        const Agent.StopUsingGameObjectFlags defend = Agent.StopUsingGameObjectFlags.DefendAfterStoppingUsingGameObject;
        if (usableMachine != null || !flags.HasAnyFlag(defend)) return;

        Logger.Debug("Agent {AgentIndex} has no machine detachment; skipping its defend of {Object}",
            __instance.Index, usedObject ?? movingToOrDefendingObject);
        flags &= ~defend;
    }
}
