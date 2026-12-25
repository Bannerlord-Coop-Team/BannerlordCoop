using Common;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.Battles.Patches.Disable;

[HarmonyPatch(typeof(CampaignWarManagerBehavior))]
internal class DisableCampaignWarManagerBehavior
{
    [HarmonyPatch(nameof(CampaignWarManagerBehavior.RegisterEvents))]
    static bool Prefix() => ModInformation.IsServer;

    // This listener adds a battle's casualties to the war between its sides, and one may start during a practice battle.
    [HarmonyPatch(nameof(CampaignWarManagerBehavior.MapEventEnded))]
    [HarmonyPrefix]
    static bool MapEventEndedPrefix(MapEvent mapEvent) => !PracticeBattles.IsPracticeBattle(mapEvent);
}
