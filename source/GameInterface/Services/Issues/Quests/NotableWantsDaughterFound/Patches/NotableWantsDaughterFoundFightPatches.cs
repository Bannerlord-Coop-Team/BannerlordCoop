using Common.Logging;
using GameInterface.Services.Locations;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Subscribe before either conversation consequence can synchronously receive a refusal.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class NotableWantsDaughterFoundFightPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<NotableWantsDaughterFoundFightPatches>();

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerAcceptsDuelFight))]
    [HarmonyPrefix]
    private static bool Duel(Quest __instance) => PrepareFight(__instance, true);

    [HarmonyPatch(typeof(Quest), nameof(Quest.PlayerRejectsDuelFight))]
    [HarmonyPrefix]
    private static bool FightTogether(Quest __instance) => PrepareFight(__instance, false);

    private static bool PrepareFight(Quest quest, bool duel)
    {
        if (!quest.IsOngoing || MobileParty.MainParty == null)
        {
            Logger.Warning("Cannot start the fight for {quest}, the quest ended or the player has no party", quest.StringId);
            return false;
        }

        var fight = ContainerProvider.TryResolve<ILocationFightRegistry>(out var registry) ? registry.Current : null;
        if (fight == null || !ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var setup))
        {
            Logger.Warning("Cannot start the fight for {quest}, the location fight is unavailable", quest.StringId);
            return false;
        }

        return setup.Prepare(quest, fight, duel);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMissionEnded))]
    [HarmonyPrefix]
    private static void MissionEnded()
    {
        if (ContainerProvider.TryResolve<INotableWantsDaughterFoundFight>(out var setup)) setup.LeaveMission();
    }
}
