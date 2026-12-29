using Common;
using HarmonyLib;
using SandBox;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>Keep the challenge on the owner's vanilla town menu and cancel only its pending arena visit.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyDuelPatches
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.StartFightWithSpy))]
    private static bool Challenge(Quest __instance) =>
        __instance.IsOngoing && !__instance._startFightWithSpy && Mission.Current != null &&
        MobileParty.MainParty != null && Settlement.CurrentSettlement == __instance._selectedSettlement &&
        LocationComplex.Current != null;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.AddAgentToAlreadySpokenList))]
    private static bool RememberAgent(Quest __instance) => __instance.IsOngoing;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.BeforeGameMenuOpenedEvent))]
    private static bool OpenTownMenu(Quest __instance)
    {
        if (__instance._startFightWithSpy && (MobileParty.MainParty == null ||
            LocationComplex.Current != __instance._selectedSettlement.LocationComplex))
            ClearPendingArena(__instance);

        return MobileParty.MainParty != null && (__instance._checkForBattleResult || __instance._startFightWithSpy);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(QuestBase), nameof(QuestBase.FinalizeQuest))]
    private static void StopChallenge(QuestBase __instance)
    {
        if (ModInformation.IsServer || __instance is not Quest quest) return;
        ClearPendingArena(quest);
        quest._checkForBattleResult = false;
    }

    private static void ClearPendingArena(Quest quest)
    {
        // PreInit normally consumes NextLocation before the co-op town menu checks it.
        if (!quest._startFightWithSpy) return;
        if (Campaign.Current.GameMenuManager.NextLocation == quest._selectedSettlement.LocationComplex?.GetLocationWithId("arena"))
            Campaign.Current.GameMenuManager.NextLocation = null;
        quest._startFightWithSpy = false;
    }

    // The JIT can inline the CampaignMission forwarder into the town menu before Harmony patches it.
    [HarmonyPostfix]
    [HarmonyPatch(typeof(SandBoxMissions), nameof(SandBoxMissions.OpenArenaDuelMission),
        new[] { typeof(string), typeof(Location), typeof(CharacterObject), typeof(bool), typeof(bool),
            typeof(Action<CharacterObject>), typeof(float), typeof(string) })]
    private static void OpenDuel(Action<CharacterObject> onDuelEnd, Mission __result)
    {
        if (onDuelEnd?.Target is Quest quest)
            __result.AddMissionBehavior(new TheSpyPartyDuelLogic(quest));
    }
}
