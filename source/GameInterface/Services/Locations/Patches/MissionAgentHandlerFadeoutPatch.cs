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
        if (!ContainerProvider.TryResolve<ILocationNpcRoster>(out var roster)) return true;

        var mission = __instance.Mission;
        // Vanilla's own guard skips the fade while the mission ends.
        var state = mission.CurrentState;
        if (state == Mission.State.EndingNextFrame || state == Mission.State.Over) return true;

        var agent = LocationCharacterGuardPatches.FindBoundAgent(mission, locationCharacter);
        if (agent != null)
        {
            agent.FadeOut(hideInstantly: false, hideMount: true);
            return false;
        }

        // No live agent is bound to this entry. A synced NPC's template match could be another NPC, so vanilla's
        // template match runs only for entries without an entry id, such as heroes.
        return roster.GetEntryId(locationCharacter) == null;
    }
}
