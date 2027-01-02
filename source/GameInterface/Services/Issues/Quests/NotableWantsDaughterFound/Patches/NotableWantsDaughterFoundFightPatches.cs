using GameInterface.Services.Locations.Patches;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Subscribe before either conversation consequence can synchronously receive a refusal.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundFightPatches
{
    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerAcceptsDuelFight))]
    [HarmonyPrefix]
    private static bool Duel(Quest __instance) => PrepareFight(__instance, true);

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerRejectsDuelFight))]
    [HarmonyPrefix]
    private static bool FightTogether(Quest __instance) => PrepareFight(__instance, false);

    private static bool PrepareFight(Quest quest, bool duel) =>
        quest.IsOngoing && MobileParty.MainParty != null && LocationFightPatches.Current is { } fight &&
        ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var setup) && setup.Prepare(quest, fight, duel);

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMissionEnded))]
    [HarmonyPrefix]
    private static void MissionEnded()
    {
        if (ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var setup)) setup.LeaveMission();
    }
}
