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
        // Vanilla's own guard skips the fade while the mission ends.
        var state = __instance.Mission.CurrentState;
        if (state == Mission.State.EndingNextFrame || state == Mission.State.Over) return true;

        foreach (var agent in Mission.Current.Agents)
        {
            if (agent.Origin != locationCharacter.AgentOrigin) continue;

            agent.FadeOut(false, true);
            return false;
        }

        // No agent was spawned from this entry. A server NPC's template match could be another NPC, so only
        // other entries, such as an unbound puppet, fall back to vanilla.
        return locationCharacter != LocationCharacterListPatches.ExitingSyncedEntry;
    }
}
