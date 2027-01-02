using Common;
using Common.Messaging;
using GameInterface.Services.Companions.Data;
using GameInterface.Services.Companions.Interfaces;
using GameInterface.Services.Companions.Messages;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;

namespace GameInterface.Services.Companions.Patches;

[HarmonyPatch(typeof(CompanionGrievanceBehavior))]
internal class CompanionGrievanceBehaviorPatches
{
    [HarmonyPatch(nameof(CompanionGrievanceBehavior.OnHourlyTick))]
    [HarmonyPrefix]
    public static bool OnHourlyTickPrefix()
    {
        if (ModInformation.IsClient) return false;

        if (!ContainerProvider.TryResolve<ICompanionGrievanceBehaviorInterface>(out var companionGrievanceBehaviorInterface)) return true;

        companionGrievanceBehaviorInterface.OnHourlyTick();

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.OnVillageRaided))]
    [HarmonyPrefix]
    public static bool OnVillageRaidedPrefix(Village village)
    {
        if (ModInformation.IsClient) return false;

        if (!ContainerProvider.TryResolve<ICompanionGrievanceBehaviorInterface>(out var companionGrievanceBehaviorInterface)) return true;

        companionGrievanceBehaviorInterface.OnVillageRaided(village);

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.OnPlayerDesertedBattle))]
    [HarmonyPrefix]
    public static bool OnPlayerDesertedBattlePrefix()
    {
        if (ModInformation.IsClient) return false;

        if (!ContainerProvider.TryResolve<ICompanionGrievanceBehaviorInterface>(out var companionGrievanceBehaviorInterface)) return true;

        // Fired within MainHeroSubstitutionScope so Hero.MainHero is available here
        companionGrievanceBehaviorInterface.OnPlayerDesertedBattle(Hero.MainHero);

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.OnDailyTick))]
    [HarmonyPrefix]
    public static bool OnDailyTickPrefix()
    {
        if (ModInformation.IsClient) return false;

        if (!ContainerProvider.TryResolve<ICompanionGrievanceBehaviorInterface>(out var companionGrievanceBehaviorInterface)) return true;

        companionGrievanceBehaviorInterface.OnDailyTick();

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.OnSessionLaunched))]
    [HarmonyPrefix]
    public static bool OnSessionLaunchedPrefix() => ModInformation.IsClient;

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.companion_grievance_accepted_consequence))]
    [HarmonyPrefix]
    public static bool CompanionGrievanceAcceptedConsequencePrefix(CompanionGrievanceBehavior __instance)
    {
        var message = new GrievanceConsequence(Hero.MainHero, GrievanceConsequenceType.Accept);
        MessageBroker.Instance.Publish(__instance, message);
        __instance._currentGrievance = null;

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.companion_grievance_consequence))]
    [HarmonyPrefix]
    public static bool CompanionGrievanceConsequencePrefix(CompanionGrievanceBehavior __instance)
    {
        var message = new GrievanceConsequence(Hero.MainHero, GrievanceConsequenceType.Repeated);
        MessageBroker.Instance.Publish(__instance, message);
        __instance._currentGrievance = null;

        return false;
    }

    [HarmonyPatch(nameof(CompanionGrievanceBehavior.companion_grievance_rejected_consequence))]
    [HarmonyPrefix]
    public static bool CompanionGrievanceRejectedConsequencePrefix(CompanionGrievanceBehavior __instance)
    {
        var message = new GrievanceConsequence(Hero.MainHero, GrievanceConsequenceType.Rejected);
        MessageBroker.Instance.Publish(__instance, message);
        __instance._currentGrievance = null;

        return false;
    }
}
