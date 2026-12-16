using Common;
using HarmonyLib;
using SandBox.Missions.MissionLogics;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.Patches;

/// <summary>Fades the agent spawned from an exiting roster entry. Vanilla fades the first agent with the
/// entry's template, which can be another NPC sharing it.</summary>
[HarmonyPatch(typeof(MissionAgentHandler), nameof(MissionAgentHandler.FadeoutExitingLocationCharacter))]
internal class MissionAgentHandlerFadeoutPatch
{
    static bool Prefix(MissionAgentHandler __instance, LocationCharacter locationCharacter)
    {
        var mission = __instance.Mission;
        // Vanilla's own guard skips the fade while the mission ends.
        var state = mission.CurrentState;
        if (state == Mission.State.EndingNextFrame || state == Mission.State.Over) return true;

        foreach (var agent in mission.Agents)
        {
            if (agent.Origin != locationCharacter.AgentOrigin) continue;

            agent.FadeOut(hideInstantly: false, hideMount: true);
            return false;
        }

        // No agent was spawned from this entry. A server NPC's template match could be another NPC, so vanilla's
        // template match runs only for entries without an entry id, such as heroes, and for local exits.
        return !ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority)
            || !authority.IsServerNpcExit(locationCharacter);
    }
}
