using HarmonyLib;
using SandBox;
using SandBox.Missions.MissionLogics;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>
/// Block blows involving puppets. Only the starter turns the fighting NPCs back into AI.
/// </summary>
[HarmonyPatch(typeof(Agent), nameof(Agent.RegisterBlow))]
internal class LocationPvpBlockPatch
{
    [HarmonyPrefix]
    private static bool Prefix(Agent __instance, Blow blow)
    {
        var mission = Mission.Current;
        if (!LocationMissionTracker.IsLocationMission(mission)) return true;

        var attacker = mission.FindAgentWithIndex(blow.OwnerId);
        var fight = LocationFightPatches.Current;
        if (fight != null)
        {
            if (fight.Busy) return fight.CanHit(attacker, __instance);

            // A first swing can start an alley fight too. Wait for the grant before anyone deals damage.
            if (attacker != null && attacker == Agent.Main && __instance.IsHuman && !__instance.IsEnemyOf(attacker))
            {
                var alley = __instance.GetComponent<CampaignAgentComponent>()?.AgentNavigator?.MemberOfAlley;
                var handler = mission.GetMissionBehavior<MissionAlleyHandler>();
                if (alley != null && handler != null)
                {
                    handler.StartCommonAreaBattle(alley);
                    return false;
                }
            }
        }

        if (IsRemotePlayerPuppet(__instance)) return false;
        if (IsRemotePlayerPuppet(attacker)) return false;

        return true;
    }

    // Matches how CoopLocationsController spawns remote players: human + AgentControllerType.None. A puppet's
    // mount counts as the puppet (village puppets ride in), so the horse can't be killed from under them either.
    private static bool IsRemotePlayerPuppet(Agent agent)
    {
        if (agent == null) return false;
        if (agent.IsMount) agent = agent.RiderAgent;

        return agent != null && agent.IsHuman && agent.Controller == AgentControllerType.None;
    }
}
