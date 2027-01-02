using Common;
using GameInterface.Services.Issues.Framework.Dispatch;
using HarmonyLib;
using SandBox.Issues;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>The framework relays the world events as the owner. Client replays must not apply penalties again.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class ProdigalSonEventPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ProdigalSonIssueBehavior), nameof(ProdigalSonIssueBehavior.CheckForIssue));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnTimedOut));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnClanChangedKingdom));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnHeroKilled));
        yield return AccessTools.Method(typeof(Quest), nameof(Quest.OnMapEventStarted));
    }

    private static bool Prefix() => ModInformation.IsServer;
}

/// <summary>Only blame the owner for hostility they initiated.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), nameof(Quest.OnWarDeclared))]
internal class ProdigalSonWarPatches
{
    private static bool Prefix(ref DeclareWarAction.DeclareWarDetail detail)
    {
        if (ModInformation.IsClient) return false;
        detail = QuestWarInitiatorPatches.DetailForOwner(detail, QuestWarInitiatorPatches.Initiator, Hero.MainHero);
        return true;
    }
}
