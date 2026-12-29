#if DEBUG
using Coop.Api.Commands;
using GameInterface.Services.Heroes.Extensions;
using GameInterface.Utils.Commands;
using Helpers;
using SandBox.BoardGames.MissionLogics;
using SandBox.CampaignBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.Locations.BoardGames.Commands;

/// <summary>Runs the lord win callback and reports which reward the game rolled.</summary>
public sealed class BoardGameLordWinCoopCommand : ICoopCommand
{
    private readonly ICommandObjectResolver resolver;

    public BoardGameLordWinCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.location";
    public string Name => "board_game_lord_win";
    public string Description => "Finishes a Hard lord game as a win in a location with board game logic.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = { new ExpectedArgs("lord", "Opposing lord name or id.") };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var boardGame = Mission.Current?.GetMissionBehavior<MissionBoardGameLogic>();
        if (boardGame == null || boardGame.IsGameInProgress)
            return CoopCommandResult.Fail("Enter a location with idle board game logic.");
        if (!resolver.TryResolveHero(args[0], out var lord, out var error)) return CoopCommandResult.Fail(error);
        if (!lord.IsLord || !lord.IsAlive || lord.IsPlayerHero()) return CoopCommandResult.Fail("Choose a living AI lord.");
        var behavior = Campaign.Current.GetCampaignBehavior<BoardGameCampaignBehavior>();
        if (behavior == null || behavior._betAmount != 0) return CoopCommandResult.Fail("Need the board game behavior with no wager.");

        behavior.SetDifficulty(BoardGameHelper.AIDifficulty.Hard);
        behavior.OnPlayerBoardGameOver(lord, BoardGameHelper.BoardGameState.Win);
        return CoopCommandResult.Ok($"renown={behavior._renownGained} relation={behavior._relationGained} influence={behavior._influenceGained}");
    }
}
#endif
