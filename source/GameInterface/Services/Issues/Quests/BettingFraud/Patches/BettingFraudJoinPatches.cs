using Common;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.UI;
using HarmonyLib;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Quest = TaleWorlds.CampaignSystem.Issues.BettingFraudIssueBehavior.BettingFraudQuest;

namespace GameInterface.Services.Issues.Quests.BettingFraud.Patches;

/// <summary>
/// Sends the owner through vanilla's betting fraud join menu and thug before the co-op tournament join,
/// and joins through the co-op tournament session instead of starting a native tournament.
/// </summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch]
internal class BettingFraudJoinPatches
{
    internal const string JoinMenuId = "menu_town_tournament_join_betting_fraud";

    [HarmonyPatch(typeof(CoopTournamentCampaignBehavior), nameof(CoopTournamentCampaignBehavior.ArenaJoinConsequence))]
    [HarmonyPrefix]
    private static bool ArenaJoinPrefix()
    {
        if (!Campaign.Current.QuestManager.Quests.OfType<Quest>().Any(quest => quest.IsOngoing) ||
            !CoopTournamentCampaignBehavior.TryGetTownContext(out var townId, out var controller))
        {
            return true;
        }

        // A tournament already past preparation can only be watched, so there is nothing to fix
        if (controller.TryGetTownSession(townId, out var snapshot) && !snapshot.IsCompleted &&
            snapshot.Phase != TournamentSessionPhase.Preparation)
        {
            return true;
        }

        GameMenu.SwitchToMenu(JoinMenuId);
        return false;
    }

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

    // Co-op switches menus while the tournament mission is up, and the thug's map talk cant open over a mission
    [HarmonyPatch(typeof(Quest), nameof(Quest.OnGameMenuOpened))]
    [HarmonyPrefix]
    private static bool GameMenuOpenedPrefix()
    {
        return Mission.Current == null;
    }

    [HarmonyPatch(typeof(Quest), nameof(Quest.StartTournamentMission))]
    [HarmonyPrefix]
    private static bool StartTournamentPrefix(Quest __instance)
    {
        if (ContainerProvider.TryResolve<IBettingFraudTournamentHandler>(out var handler))
        {
            handler.SendBriefing(__instance);
        }

        // Switching straight to preparation races the session update, which sends a player who isnt enrolled yet back to town
        GameMenu.SwitchToMenu(CoopTournamentCampaignBehavior.TownArenaMenuId);
        CoopTournamentCampaignBehavior.RequestArenaJoin();
        return false;
    }
}
