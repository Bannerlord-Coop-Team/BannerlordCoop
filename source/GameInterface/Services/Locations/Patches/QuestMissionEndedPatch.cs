using Common;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Locations.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMissionEnded))]
internal class QuestMissionEndedPatch
{
    private static void Postfix()
    {
        // An arena also fires BeforeMissionOpened and never publishes PlayerLeftLocation.
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            characters.Clear();
    }
}
