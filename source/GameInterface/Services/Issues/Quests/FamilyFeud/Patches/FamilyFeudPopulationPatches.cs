using Common;
using GameInterface.Services.Locations;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace GameInterface.Services.Issues.Quests.FamilyFeud.Patches;

/// <summary>Capture the owner's native quest characters at acceptance.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.QuestAcceptedConsequences))]
internal class FamilyFeudAcceptedPatch
{
    private static void Prefix(Quest __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            __state = characters.Capture(__instance, () => __instance.IsOngoing);
    }

    private static void Finalizer(IDisposable __state) => __state?.Dispose();
}

/// <summary>Populate the two villages once and wait for the notable's gang before the confrontation.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class FamilyFeudPopulationPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.OnBeforeMissionOpened))]
    private static bool BeforeOpen(Quest __instance)
    {
        if (!ModInformation.IsClient || !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            return true;

        // The giver's village needs the culprit even on a guest, which never gets the population event.
        if (Settlement.CurrentSettlement == null) return false;
        if (!__instance._checkForMissionEvents)
        {
            using (characters.Capture(__instance, () => __instance.IsOngoing))
                __instance.LocationCharactersAreReadyToSpawn(null);
            return false;
        }

        // Retagging the notable cannot move an already spawned host agent. Keep its real position.
        var village = Settlement.CurrentSettlement.LocationComplex.GetLocationWithId("village_center");
        if (village == null) return false;
        __instance._notableThugs ??= new List<LocationCharacter>();
        __instance._notableThugs.Clear();
        using (characters.Capture(__instance, () => __instance.IsOngoing, __instance._targetNotable))
            village.AddLocationCharacters(__instance.CreateNotablesThugs, Settlement.CurrentSettlement.Culture,
                LocationCharacter.CharacterRelations.Neutral,
                TaleWorlds.Library.MathF.Ceiling(Campaign.Current.Models.IssueModel.GetIssueDifficultyMultiplier() * 3f));
        return false;
    }

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.LocationCharactersAreReadyToSpawn))]
    private static bool SkipDuplicate()
        => !ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority) || !authority.IsReplayingNativePopulation;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Quest.multi_character_conversation_on_condition))]
    private static bool AllowConversation(Quest __instance)
        => !ModInformation.IsClient || !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters) ||
            characters.Ready(__instance);
}

/// <summary>Village menu Talk starts once. Let the targeted notable's group finish admission first.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(MissionConversationLogic), nameof(MissionConversationLogic.OnMissionTick))]
internal class FamilyFeudOpeningConversationPatch
{
    private static bool Prefix(MissionConversationLogic __instance)
    {
        if (__instance._conversationStarted || __instance._teleportNearCharacter?.HeroObject == null ||
            __instance.ConversationAgent?.Character != __instance._teleportNearCharacter) return true;

        return !ModInformation.IsClient || !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters) ||
            !characters.WaitingForGroup(__instance._teleportNearCharacter.HeroObject);
    }
}
