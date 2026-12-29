using Common;
using Common.Logging;
using GameInterface.Services.Issues.Framework.Interface;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>Keep the conversation on the owner and send its choices before the corresponding ending.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest))]
internal class ProdigalSonBranchPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<ProdigalSonBranchPatches>();

    [HarmonyPatch(nameof(Quest.GetTargetHeroDialogFlow))]
    [HarmonyPostfix]
    private static void LeaderDialog(Quest __instance, DialogFlow __result)
    {
        if (ModInformation.IsServer) return;

        var found = 0;
        foreach (var line in __result.Lines)
        {
            switch (line.Text?.GetID())
            {
                case "M0vxXQGB":
                    line.ConsequenceDelegate += () => BeforeBranch(__instance, ProdigalSonBranch.TalkedToLeader);
                    found++;
                    break;
                case "9pTkQ5o2":
                    line.ConsequenceDelegate += () => BeforeBranch(__instance, ProdigalSonBranch.TriedPersuasion);
                    found++;
                    break;
            }
        }
        if (found != 2) Logger.Error("Found {count} of 2 gang leader choices for {quest}", found, __instance.StringId);
    }

    [HarmonyPatch(nameof(Quest.FinishQuestSuccess1))]
    [HarmonyPrefix]
    private static bool FreedSon(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.FreedSon);

    [HarmonyPatch(nameof(Quest.FinishQuestSuccess3))]
    [HarmonyPrefix]
    private static bool Persuaded(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.Persuaded);

    [HarmonyPatch(nameof(Quest.FinishQuestSuccess4))]
    [HarmonyPrefix]
    private static bool PaidDebt(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.PaidDebt);

    [HarmonyPatch(nameof(Quest.FinishQuestFail2))]
    [HarmonyPrefix]
    private static bool LostFight(Quest __instance) => BeforeBranch(__instance, ProdigalSonBranch.LostFight);

    internal static bool BeforeBranch(Quest quest, ProdigalSonBranch branch) =>
        !ContainerProvider.TryResolve<IOutcomeDispatcher>(out var dispatcher) ||
        dispatcher.BeforeQuestBranch(quest, (byte)branch);
}
