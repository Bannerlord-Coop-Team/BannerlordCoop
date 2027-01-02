using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Quest = TaleWorlds.CampaignSystem.Issues.LadysKnightOutIssueBehavior.LadysKnightOutIssueQuest;

namespace GameInterface.Services.Issues.Quests.LadysKnightOut.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LadysKnightOutEventPatches
{
    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnMapEventStarted))]
    [HarmonyPostfix]
    private static void MapEventPostfix(MapEvent mapEvent, PartyBase attackerParty, PartyBase defenderParty)
    {
        if (mapEvent.IsForcingSupplies || mapEvent.IsForcingVolunteers) return;
        Run(quest =>
        {
            // A captive owner with no party cannot be the attacker, and vanilla's PartyBase.MainParty would throw.
            if (MobileParty.MainParty == null) return;
            quest.OnMapEventStarted(mapEvent, attackerParty, defenderParty);
        });
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
    [HarmonyPrefix]
    private static void WarDeclaredPrefix(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return;
        var initiator = QuestWarInitiatorPatches.Initiator ?? ResolvedMainHeroContext.ResolvedMainHero;
        detail = QuestWarInitiatorPatches.DetailForOwner(detail, initiator, Hero.MainHero);
    }

    [HarmonyPatch(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnSettlementLeft))]
    [HarmonyPostfix]
    private static void DeparturePostfix(MobileParty party, Settlement settlement) =>
        Run(quest => quest.OnSettlementLeft(party, settlement));

    private static void Run(Action<Quest> listener)
    {
        if (ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher)) dispatcher.RunAsOwners(listener);
    }
}

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class LadysKnightOutWorldListenerPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { nameof(Quest.OnMapEventStarted), nameof(Quest.OnHeroKilled),
            nameof(Quest.OnSettlementLeft), nameof(Quest.OnTimedOut) })
            yield return AccessTools.DeclaredMethod(typeof(Quest), name);
    }

    private static bool Prefix() => ModInformation.IsServer;
}
