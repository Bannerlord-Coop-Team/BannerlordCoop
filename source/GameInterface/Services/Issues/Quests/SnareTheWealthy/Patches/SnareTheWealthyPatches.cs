using Common;
using Common.Messaging;
using GameInterface.Services.MobileParties.Messages.Behavior;
using HarmonyLib;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using Behavior = SandBox.Issues.SnareTheWealthyIssueBehavior;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;

namespace GameInterface.Services.Issues.Quests.SnareTheWealthy.Patches;

/// <summary>Leaves journal and mission dialogue on the owner and sends party changes to the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class SnareTheWealthyPatches
{
    // Capture can remove the party between the offer and the server's precondition check.
    [HarmonyPatch(typeof(Issue), nameof(Issue.CanPlayerTakeQuestConditions))]
    [HarmonyPrefix]
    private static bool CanTake(ref bool __result, ref IssueBase.PreconditionFlags flag)
    {
        if (MobileParty.MainParty != null) return true;
        flag = IssueBase.PreconditionFlags.None;
        __result = false;
        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.SetDialogs))]
    [HarmonyPrefix]
    private static bool Dialogs() => ModInformation.IsClient;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnQuestAccepted))]
    [HarmonyPrefix]
    private static bool Accepted() => ModInformation.IsClient;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnGameMenuOpened))]
    [HarmonyPrefix]
    private static bool OpenMenu() => ModInformation.IsClient && MobileParty.MainParty != null;

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnMapEventEnded))]
    [HarmonyPrefix]
    private static bool LocalBattleEnded() => false;

    [HarmonyPatch(typeof(Quest), nameof(Quest.SpawnQuestParties))]
    [HarmonyPrefix]
    private static bool Spawn(Quest __instance)
    {
        if (ModInformation.IsServer) return true;
        if (ContainerProvider.TryResolve<SnareTheWealthyEncounterHandler>(out var encounters))
            encounters.HireEscort(__instance);
        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.StartEncounterDialogue))]
    [HarmonyPrefix]
    private static bool MeetGang(Quest __instance) =>
        BeginConversation(__instance, SnareTheWealthyAction.MeetGang);

    [HarmonyPatch(typeof(Quest), nameof(Quest.StartDialogueWithoutCaravan))]
    [HarmonyPrefix]
    private static bool VisitAlone(Quest __instance) =>
        BeginConversation(__instance, SnareTheWealthyAction.VisitAlone);

    private static bool BeginConversation(Quest quest, SnareTheWealthyAction action)
    {
        if (ModInformation.IsServer || MobileParty.MainParty?.CurrentSettlement != quest._targetSettlement ||
            quest._gangParty?.IsActive != true || quest._caravanParty?.IsActive != true ||
            quest._gangParty.MapEvent != null || quest._caravanParty.MapEvent != null) return false;

        quest._canEncounterConversationStart = false;
        if (!ContainerProvider.TryResolve<SnareTheWealthyEncounterHandler>(out var encounters) ||
            !encounters.Request(quest, action)) return false;

        // The menu opens inside the approved entry, where FinishPostfix doesn't hold the party. Still heading for the
        // village, it would enter again every tick and reopen this conversation.
        MobileParty.MainParty.SetMoveModeHold();
        MobileParty.MainParty.SetNavigationModeHold();
        MessageBroker.Instance.Publish(quest, new PartyBehaviorChangeAttempted(MobileParty.MainParty));
        return true;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.StartBattle))]
    [HarmonyPrefix]
    private static bool Fight(Quest __instance, Choice playerChoice)
    {
        if (ModInformation.IsClient && ContainerProvider.TryResolve<SnareTheWealthyEncounterHandler>(out var encounters))
            encounters.StartBattle(__instance, playerChoice);
        return false;
    }
}

/// <summary>The server drives the escort and applies the consequences, including during timeout replay.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class SnareTheWealthyServerMethodsPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.DeclaredMethod(typeof(Behavior), nameof(Behavior.OnCheckForIssue));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.HourlyTick));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnSettlementLeft));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnPartyJoinedArmy));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnVillageStateChanged));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnWarDeclared));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnSettlementOwnerChanged));
        yield return AccessTools.DeclaredMethod(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    private static bool Prefix() => ModInformation.IsServer;
}
