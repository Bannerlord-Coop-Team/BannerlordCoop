using Common;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.Localization;
using Quest = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssueQuest;
using Issue = TaleWorlds.CampaignSystem.Issues.LordsNeedsTutorIssueBehavior.LordsNeedsTutorIssue;

namespace GameInterface.Services.Issues.Quests.LordsNeedsTutor.Patches;

[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(IssueBase), nameof(IssueBase.IssueFinalized))]
internal class TutorDismissalCleanupPatch
{
    private static void Prefix(IssueBase __instance)
    {
        if (ModInformation.IsClient || __instance is not Issue || __instance.IssueQuest is not Quest quest ||
            !quest.IsOngoing || quest._startQuestLog == null) return;
        if (!ContainerProvider.TryResolve<IIssueOwnerResolver>(out var resolver)) return;
        // At server startup the ownership registry is empty, but the pupil still names the owning clan.
        if (!resolver.TryResolveOwnerHero(__instance, out var owner)) owner = quest._youngHero.CompanionOf?.Leader;
        if (owner == null) return;
        using (new MainHeroSubstitutionScope(owner, owner.PartyBelongedTo))
        {
            // Ownerless dismissal skips the native giver-death cancellation log.
            if (__instance.IssueOwner.IsDead)
            {
                var log = new TextObject("{=rTvWdMXF}{DIED_HERO.LINK} died and your agreement with {?DIED_HERO.GENDER}her{?}him{\\?} canceled.");
                StringHelpers.SetCharacterProperties("DIED_HERO", __instance.IssueOwner.CharacterObject, log);
                quest.AddLog(log);
            }
            quest.FinalizeQuest();
            quest.AfterFinalize();
        }
    }
}
