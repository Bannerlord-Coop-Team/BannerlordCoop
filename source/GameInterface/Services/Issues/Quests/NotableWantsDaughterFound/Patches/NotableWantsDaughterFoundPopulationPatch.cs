using Common;
using GameInterface.Registry.Auto;
using GameInterface.Services.Locations;
using HarmonyLib;
using System;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Daughter = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>Share the two original village entries created by the owner's quest.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Daughter), nameof(Daughter.OnBeforeMissionOpened))]
internal class NotableWantsDaughterFoundLocationPatch
{
    private static void Prefix(QuestBase __instance, out IDisposable __state)
    {
        __state = null;
        if (ModInformation.IsClient && ContainerProvider.TryResolve<ILocationMissionCharacters>(out var characters))
            __state = characters.Capture(__instance, () => __instance.IsOngoing);
    }

    private static void Finalizer(IDisposable __state) => __state?.Dispose();
}

/// <summary>Give the rogue his encounter weapon without changing his campaign equipment.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Daughter))]
internal class NotableWantsDaughterFoundPopulationPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(nameof(Daughter.HandleRogueEquipment))]
    private static bool SkipCampaignEquipment() => ModInformation.IsServer;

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
