using Common.Logging;
using HarmonyLib;
using Serilog;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// Vanilla hands <see cref="Agent.AfterStoppedUsingMissionObject"/> a null machine for a siege crew member outside the
/// machine's detachment but still asks it to defend, and defending with no machine crashes the mission tick (#5171);
/// why the crew member left its detachment is tracked in #5312.
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.AfterStoppedUsingMissionObject))]
[HarmonyPatchCategory(MissionModule.StationUsePatchCategory)]
internal class DetachedCrewDefendPatch
{
    private static readonly ILogger Logger = LogManager.GetLogger<DetachedCrewDefendPatch>();

    // Drops the defend request when StopUsingGameObjectAux found no machine, as it already does for auto-attach.
    private static void Prefix(Agent __instance, UsableMachine usableMachine, UsableMissionObject usedObject,
        UsableMissionObject movingToOrDefendingObject, ref Agent.StopUsingGameObjectFlags flags)
    {
        const Agent.StopUsingGameObjectFlags defend = Agent.StopUsingGameObjectFlags.DefendAfterStoppingUsingGameObject;
        if (usableMachine != null || !flags.HasAnyFlag(defend)) return;

        Logger.Warning("Agent {AgentIndex} has no machine to defend {Object} for; skipped the defend " +
            "(Controller {Controller}, Detachable {IsDetachable}, Formation {FormationIndex}, Detachment {Detachment})",
            __instance.Index, usedObject ?? movingToOrDefendingObject, __instance.Controller,
            __instance.IsDetachableFromFormation, __instance.Formation?.Index, __instance.Detachment);
        flags &= ~defend;
    }
}
