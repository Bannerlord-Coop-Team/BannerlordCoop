using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Agents.Extensions;
using Missions.Tournaments;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Patches;

/// <summary>
/// In a co-op battle only its owner's death message kills a puppet. Blows on one already go to the owner, but another mod can
/// call <see cref="Agent.Die"/> itself, for example from <see cref="MissionBehavior.OnRegisterBlow"/>, which still runs for them.
/// Tournament clients likewise wait for the host to confirm its fighters' knockouts.
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.Die))]
[HarmonyPatchCategory(MissionModule.PuppetDeathPatchCategory)]
internal class PuppetDeathPatch
{
    [HarmonyPrefix]
    private static bool Prefix(Agent __instance, Blow b)
    {
        if (BattleSpawnConfig.Enabled && BattleSpawnGate.IsCoopBattleActive)
            return !__instance.IsPuppet() || BattleSpawnGate.IsReplicatedDeath(__instance);

        var tournament = __instance.Mission?.GetMissionBehavior<CoopTournamentController>();
        return tournament == null || !tournament.TryDeferHostFighterDeath(__instance, b);
    }
}
