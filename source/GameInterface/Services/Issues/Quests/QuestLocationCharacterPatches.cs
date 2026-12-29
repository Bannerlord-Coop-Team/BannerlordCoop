using Common;
using GameInterface.Registry.Auto;
using GameInterface.Services.Locations;
using HarmonyLib;
using SandBox.Conversation.MissionLogics;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Daughter = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;
using Feud = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;
using Son = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;
using Spy = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests;

/// <summary>Keep the original native entries on the player whose quest installed the listeners.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class QuestLocationCharacterPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Son), nameof(Son.BeforeMissionOpened));
        yield return AccessTools.Method(typeof(Spy), nameof(Spy.OnMissionStarted));
        yield return AccessTools.Method(typeof(Daughter), nameof(Daughter.OnBeforeMissionOpened));
        yield return AccessTools.Method(typeof(Feud), nameof(Feud.QuestAcceptedConsequences));
    }

    private static void Prefix(QuestBase __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            __state = characters.Capture(__instance, () => __instance.IsOngoing);
    }

    private static void Finalizer(IDisposable __state) => __state?.Dispose();
}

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

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Feud))]
internal class FamilyFeudPopulationPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(nameof(Feud.OnBeforeMissionOpened))]
    private static bool BeforeOpen(Feud __instance)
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
    [HarmonyPatch(nameof(Feud.LocationCharactersAreReadyToSpawn))]
    private static bool SkipDuplicate()
        => !ContainerProvider.TryResolve<ILocationNpcAuthorityState>(out var authority) || !authority.IsReplayingNativePopulation;

    [HarmonyPrefix]
    [HarmonyPatch(nameof(Feud.multi_character_conversation_on_condition))]
    private static bool AllowConversation(Feud __instance)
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

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Daughter))]
internal class DaughterPopulationPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(nameof(Daughter.HandleRogueEquipment))]
    private static bool SkipCampaignEquipment() => !ModInformation.IsClient;

    [HarmonyPostfix]
    [HarmonyPatch(nameof(Daughter.CreateQuestLocationCharacter))]
    private static void EquipRogue(Daughter __instance, LocationCharacter __result)
    {
        if (!ModInformation.IsClient || __result.Character != __instance._rogueHero.CharacterObject) return;
        // This encounter spawns in battle equipment. Edit only its temporary copy.
        using var scope = new TransientEquipmentSyncScope();
        var equipment = __instance._rogueHero.BattleEquipment.Clone();
        for (var slot = EquipmentIndex.WeaponItemBeginSlot; slot < EquipmentIndex.NumAllWeaponSlots; slot++)
            if (equipment[slot].Item?.WeaponComponent?.PrimaryWeapon?.IsShield == true)
                equipment[slot] = default;
        equipment[EquipmentIndex.WeaponItemBeginSlot] =
            new EquipmentElement(MBObjectManager.Instance.GetObject<ItemObject>("short_sword_t3"));
        __result.AgentData.Equipment(equipment);
    }
}

/// <summary>The first house tick looks up the son and collects all opponents in one pass.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Son), nameof(Son.OnMissionTick))]
internal class ProdigalSonPopulationPatch
{
    private static bool Prefix(Son __instance)
    {
        if (CampaignMission.Current?.Location != __instance._targetHouse) return true;
        return !ModInformation.IsClient || !ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters) ||
            characters.Ready(__instance);
    }
}
