using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Agents.Extensions;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// In a co-op battle only its owner's death message kills a puppet. Blows on one already go to the owner, but another mod can
/// call <see cref="Agent.Die"/> itself, for example from <see cref="MissionBehavior.OnRegisterBlow"/>, which still runs for them.
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.Die))]
[HarmonyPatchCategory(MissionModule.PuppetDeathPatchCategory)]
internal class PuppetDeathPatch
{
    // Skips a kill the owner didn't send, otherwise the puppet is dead on this client only.
    [HarmonyPrefix]
    private static bool Prefix(Agent __instance)
    {
        if (!BattleSpawnConfig.Enabled || !BattleSpawnGate.IsCoopBattleActive) return true;

        if (!__instance.IsPuppet()) return true;

        return BattleSpawnGate.IsReplicatedDeath(__instance);
    }
}
