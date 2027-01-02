using Common;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Tournaments.Data;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Localization;

namespace GameInterface.Services.Tournaments.UI;

public sealed class CoopTournamentCampaignBehavior : CampaignBehaviorBase
{
    public const string PreparationMenuId = "coop_tournament_preparation";
    public const string ActiveMenuId = "coop_tournament_active";

    internal const string TownCenterMenuId = "town";
    internal const string TownArenaMenuId = "town_arena";

    public override void RegisterEvents()
    {
        CampaignEvents.OnSessionLaunchedEvent.AddNonSerializedListener(this, AddGameMenus);
    }

    public override void SyncData(IDataStore dataStore)
    {
    }

    private static void AddGameMenus(CampaignGameStarter starter)
    {
        if (ModInformation.IsClient)
            AddArenaOptions(starter);

        starter.AddGameMenu(
            PreparationMenuId,
            "{=coop_tournament_preparation_description}Lords in tournament: {TOURNAMENT_LORD_COUNT}\n\nTournament prize: {TOURNAMENT_PRIZE}\n\nEnrolled competitors:\n{TOURNAMENT_PLAYERS}",
            InitializePreparationMenu,
            GameMenu.MenuOverlayType.SettlementWithBoth,
            GameMenu.MenuFlags.None,
            null);

        starter.AddGameMenuOption(
            PreparationMenuId,
            "coop_tournament_start",
            "{=coop_tournament_start}Start tournament",
            StartCondition,
            StartConsequence,
            false,
            0,
            false,
            null);

        starter.AddGameMenuOption(
            PreparationMenuId,
            "coop_tournament_leave_preparation",
            "{=coop_tournament_leave_preparation}Leave tournament",
            LeavePreparationCondition,
            LeavePreparationConsequence,
            true,
            1,
            false,
            null);

        starter.AddGameMenu(
            ActiveMenuId,
            "{=coop_tournament_active_description}The tournament is currently in progress.",
            InitializeActiveMenu,
            GameMenu.MenuOverlayType.SettlementWithBoth,
            GameMenu.MenuFlags.None,
            null);

        starter.AddGameMenuOption(
            ActiveMenuId,
            "coop_tournament_resume",
            "{=coop_tournament_resume}Continue tournament",
            ResumeCondition,
            ResumeConsequence,
            false,
            0,
            false,
            null);

        starter.AddGameMenuOption(
            ActiveMenuId,
            "coop_tournament_spectate",
            "{=coop_tournament_spectate}Spectate tournament",
            SpectateCondition,
            SpectateConsequence,
            false,
            0,
            false,
            null);

        starter.AddGameMenuOption(
            ActiveMenuId,
            "coop_tournament_back_to_town",
            "{=coop_tournament_back_to_town}Leave tournament",
            BackToTownCondition,
            BackToTownConsequence,
            true,
            1,
            false,
            null);
    }

    private static void AddArenaOptions(CampaignGameStarter starter)
    {
        starter.AddGameMenuOption(
            TownArenaMenuId,
            "coop_join_tournament",
            "{=LN09ZLXZ}Join the tournament",
            ArenaJoinCondition,
            ArenaJoinConsequence,
            false,
            1,
            false,
            null);

        starter.AddGameMenuOption(
            TownArenaMenuId,
            "coop_tournament_leaderboard",
            "{=vGF5S2hE}Leaderboard",
            LeaderboardCondition,
            LeaderboardConsequence,
            false,
            3,
            false,
            null);
    }

    internal static bool IsSupportedTournament(TournamentGame tournamentGame)
        => tournamentGame?.GetType() == typeof(FightTournamentGame);

    internal static string EnterTournamentAndGetMenuId()
    {
        if (!TryGetCurrentTournament(out var tournamentGame) ||
            !IsSupportedTournament(tournamentGame) ||
            !TryGetTownContext(out var townId, out var controller))
        {
            return TownArenaMenuId;
        }

        // snapshot is null when the town has no tournament session yet
        controller.TryGetTownSession(townId, out var snapshot);
        if (!CanJoin(snapshot))
        {
            return ActiveMenuId;
        }

        if (IsEnrolledInPreparation(snapshot, controller))
        {
            return PreparationMenuId;
        }

        if (TryGetRedirectMenu(snapshot, out var redirectMenuId))
        {
            return redirectMenuId;
        }

        RequestArenaJoin(townId, controller, snapshot);
        return PreparationMenuId;
    }

    private static bool ArenaJoinCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
        if (!TryGetCurrentTournament(out var tournamentGame))
            return false;

        if (!IsSupportedTournament(tournamentGame))
        {
            args.IsEnabled = false;
            args.Tooltip = new TextObject(
                "{=coop_tournament_unsupported}Cooperative tournaments support only the standard Fight Tournament in Bannerlord v1.4.7.");
            return true;
        }

        if (!TryGetTownContext(out var townId, out var controller))
            return false;

        if (controller.TryGetTownSession(townId, out var snapshot))
        {
            if (IsLocalMissionMember(snapshot, controller.LocalControllerId))
                return false;
            if (!snapshot.IsCompleted && snapshot.Phase != TournamentSessionPhase.Preparation)
            {
                args.IsEnabled = true;
                return true;
            }
        }

        args.IsEnabled = true;
        return true;
    }

    private static void ArenaJoinConsequence(MenuCallbackArgs args)
    {
        if (!TryGetTownContext(out var townId, out var controller))
        {
            return;
        }

        // snapshot is null when the town has no tournament session yet
        controller.TryGetTownSession(townId, out var snapshot);
        if (TryGetRedirectMenu(snapshot, out var redirectMenuId))
        {
            GameMenu.SwitchToMenu(redirectMenuId);
            return;
        }

        RequestArenaJoin(townId, controller, snapshot);
    }

    private static bool TryGetRedirectMenu(TournamentSessionSnapshot snapshot, out string menuId)
    {
        menuId = null;
        if (!CanJoin(snapshot) || !ContainerProvider.TryResolve<IEnumerable<IArenaJoinRedirect>>(out var redirects))
        {
            return false;
        }

        foreach (var redirect in redirects)
        {
            if (redirect.TryGetRedirectMenu(out menuId))
            {
                return true;
            }
        }

        return false;
    }

    // Finishes a join IArenaJoinRedirect sent to its own menu, without asking the redirect again.
    // TournamentUIController only moves an enrolled player on to the preparation menu from town_arena.
    internal static void FinishRedirectedJoin()
    {
        GameMenu.SwitchToMenu(TownArenaMenuId);
        if (!TryGetTownContext(out var townId, out var controller))
        {
            return;
        }

        // snapshot is null when the town has no tournament session yet
        controller.TryGetTownSession(townId, out var snapshot);
        // A second join click sent before the first was answered can finish after the player is enrolled
        if (IsEnrolledInPreparation(snapshot, controller))
        {
            GameMenu.SwitchToMenu(PreparationMenuId);
            return;
        }

        RequestArenaJoin(townId, controller, snapshot);
    }

    private static void RequestArenaJoin(string townId, ITournamentUIController controller, TournamentSessionSnapshot snapshot)
    {
        if (StartsNewSession(snapshot))
        {
            controller.RequestJoin(townId, null, 0);
            return;
        }

        if (snapshot.Phase == TournamentSessionPhase.Preparation)
        {
            controller.RequestJoin(townId, snapshot.SessionId, snapshot.Revision);
            return;
        }

        GameMenu.SwitchToMenu(ActiveMenuId);
    }

    // A tournament already past preparation can only be watched, a missing or completed one starts a new session
    private static bool CanJoin(TournamentSessionSnapshot snapshot)
    {
        return StartsNewSession(snapshot) || snapshot.Phase == TournamentSessionPhase.Preparation;
    }

    private static bool IsEnrolledInPreparation(TournamentSessionSnapshot snapshot, ITournamentUIController controller)
    {
        return snapshot?.Phase == TournamentSessionPhase.Preparation &&
            IsLocalMissionMember(snapshot, controller.LocalControllerId);
    }

    private static bool StartsNewSession(TournamentSessionSnapshot snapshot) => snapshot == null || snapshot.IsCompleted;

    private static bool LeaderboardCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Leaderboard;
        return Settlement.CurrentSettlement?.IsTown == true;
    }

    private static void LeaderboardConsequence(MenuCallbackArgs args)
    {
        args.MenuContext?.OpenTournamentLeaderboards();
    }

    private static bool TryGetCurrentTournament(out TournamentGame tournamentGame)
    {
        tournamentGame = null;
        var town = Settlement.CurrentSettlement?.Town;
        if (town == null)
            return false;

        tournamentGame = Campaign.Current?.TournamentManager?.GetTournamentGame(town);
        return tournamentGame != null;
    }

    private static bool IsLocalMissionMember(
        TournamentSessionSnapshot snapshot,
        string controllerId)
    {
        return snapshot.FindPlayerContestant(controllerId) != null ||
               snapshot.SpectatorControllerIds.Contains(controllerId);
    }

    private static void InitializePreparationMenu(MenuCallbackArgs args)
    {
        args.MenuTitle = new TextObject("{=coop_tournament_preparation_title}Tournament Preparation");

        if (!TryGetTownContext(out var townId, out var controller)) return;

        int lordCount = controller.TryGetTownSession(townId, out var snapshot)
            ? snapshot.Contestants.Count(contestant => contestant.IsLord)
            : 0;
        MBTextManager.SetTextVariable("TOURNAMENT_LORD_COUNT", lordCount);
        MBTextManager.SetTextVariable("TOURNAMENT_PRIZE", controller.GetPreparationPrizeName(townId));
        MBTextManager.SetTextVariable("TOURNAMENT_PLAYERS", controller.GetPreparationPlayerNames(townId));
    }

    private static void InitializeActiveMenu(MenuCallbackArgs args)
    {
        args.MenuTitle = new TextObject("{=coop_tournament_active_title}Active Tournament");
    }

    private static bool StartCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Submenu;
        args.IsEnabled = TryGetTownContext(out var townId, out var controller) &&
                         controller.CanStartPreparation(townId);
        return true;
    }

    private static void StartConsequence(MenuCallbackArgs args)
    {
        if (TryGetTownContext(out var townId, out var controller))
            controller.RequestStart(townId);
    }

    private static bool LeavePreparationCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Leave;

        args.IsEnabled = !TryGetTownContext(out var townId, out var controller) ||
                         !controller.TryGetTownSession(townId, out _) ||
                         controller.CanLeavePreparation(townId);
        return true;
    }

    private static void LeavePreparationConsequence(MenuCallbackArgs args)
    {
        if (TryGetTownContext(out var townId, out var controller) &&
            controller.CanLeavePreparation(townId))
        {
            controller.RequestLeavePreparation(townId);
            return;
        }

        GameMenu.SwitchToMenu(TownCenterMenuId);
    }

    private static bool SpectateCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Mission;
        args.IsEnabled = TryGetTownContext(out var townId, out var controller) &&
                         controller.CanSpectate(townId);
        return args.IsEnabled;
    }

    private static bool ResumeCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Mission;
        args.IsEnabled = TryGetTownContext(out var townId, out var controller) &&
                         controller.CanResume(townId);
        return args.IsEnabled;
    }

    private static void ResumeConsequence(MenuCallbackArgs args)
    {
        if (TryGetTownContext(out var townId, out var controller) &&
            controller.TryGetTownSession(townId, out var snapshot))
            controller.RequestJoin(townId, snapshot.SessionId, snapshot.Revision);
    }

    private static void SpectateConsequence(MenuCallbackArgs args)
    {
        if (TryGetTownContext(out var townId, out var controller))
            controller.RequestSpectate(townId);
    }

    private static bool BackToTownCondition(MenuCallbackArgs args)
    {
        args.optionLeaveType = GameMenuOption.LeaveType.Leave;
        return true;
    }

    private static void BackToTownConsequence(MenuCallbackArgs args)
    {
        if (TryGetTownContext(out var townId, out var controller))
            controller.ReleaseReservedSlot(townId);

        GameMenu.SwitchToMenu(TownCenterMenuId);
    }

    private static bool TryGetTownContext(out string townId, out ITournamentUIController controller)
    {
        townId = null;
        controller = null;

        var town = Settlement.CurrentSettlement?.Town;
        if (town == null ||
            !ContainerProvider.TryResolve<TournamentUIController>(out var resolvedController) ||
            !ContainerProvider.TryResolve<IObjectManager>(out var objectManager) ||
            !objectManager.TryGetId(town, out townId))
            return false;

        controller = resolvedController;
        return true;
    }
}
