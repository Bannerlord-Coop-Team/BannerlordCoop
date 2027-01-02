using Common;
using GameInterface.Services.Issues.Framework.Dispatch;
using HarmonyLib;
using SandBox.Issues;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty.Patches;

/// <summary>The framework relays world events as the owner and replays the resulting ending on clients.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class TheSpyPartyEventPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(TheSpyPartyIssueQuestBehavior), nameof(TheSpyPartyIssueQuestBehavior.OnCheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnSettlementOwnerChanged));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

/// <summary>The owner's own high crime rating can also make vanilla blame them for another player's war.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
internal class TheSpyPartyWarPatches
{
    private static bool Prefix(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return false;
        var initiator = QuestWarInitiatorPatches.Initiator;
        detail = QuestWarInitiatorPatches.DetailForOwner(detail, initiator, Hero.MainHero);
        if (detail == DeclareWarAction.DeclareWarDetail.CausedByCrimeRatingChange && initiator != Hero.MainHero)
            detail = DeclareWarAction.DeclareWarDetail.Default;
        return true;
    }
}
