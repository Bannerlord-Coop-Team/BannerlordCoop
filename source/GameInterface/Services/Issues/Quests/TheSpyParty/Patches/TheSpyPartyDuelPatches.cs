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
    private static bool Challenge(Quest __instance)
    {
        if (!__instance.IsOngoing || __instance._startFightWithSpy) return false;

        // A siege or capture can move the owner or take their party before the conversation ends.
        var stillInQuestTown = MobileParty.MainParty != null && Settlement.CurrentSettlement == __instance._selectedSettlement;
        return stillInQuestTown && Mission.Current != null && LocationComplex.Current != null;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(Quest), nameof(Quest.BeforeGameMenuOpenedEvent))]
    private static bool OpenTownMenu(Quest __instance)
    {
        if (__instance._startFightWithSpy && (MobileParty.MainParty == null ||
            LocationComplex.Current != __instance._selectedSettlement.LocationComplex))
            ClearPendingArena(__instance);

        return __instance._startFightWithSpy;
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
        if (!quest._startFightWithSpy) return;
        // Left set, NextLocation would send the co-op town menu to the arena for a normal visit.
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
