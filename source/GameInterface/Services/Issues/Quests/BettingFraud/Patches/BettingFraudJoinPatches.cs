using Common;
using Common.Logging;
using GameInterface.Services.Tournaments.UI;
using HarmonyLib;
using Serilog;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Patches;

/// <summary>
/// Joins the tournament from vanilla's betting fraud join menu through the co-op tournament session instead of
/// starting a native tournament.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class BettingFraudJoinPatches
{
    private static readonly ILogger Logger = LogManager.GetLogger<BettingFraudJoinPatches>();

    // Vanilla rolls a new prize for the player here, the server owns the tournament's prize
    [HarmonyPatch(typeof(BettingFraudIssueBehavior), nameof(BettingFraudIssueBehavior.game_menu_tournament_join_on_init))]
    [HarmonyPrefix]
    private static bool JoinMenuInitPrefix()
    {
        var tournamentGame = Campaign.Current.TournamentManager.GetTournamentGame(Settlement.CurrentSettlement.Town);
        if (tournamentGame != null)
        {
            GameTexts.SetVariable("MENU_TEXT", tournamentGame.GetMenuText());
        }

        return false;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.StartTournamentMission))]
    [HarmonyPrefix]
    private static bool StartTournamentPrefix(Quest __instance)
    {
        if (ContainerProvider.TryResolve<IBettingFraudTournamentHandler>(out var handler))
        {
            handler.SendBriefing(__instance);
        }
        else
        {
            Logger.Warning("Could not resolve the betting fraud handler, joining {quest} without sending the directive", __instance.StringId);
        }

        CoopTournamentCampaignBehavior.FinishRedirectedJoin();
        return false;
    }
}
