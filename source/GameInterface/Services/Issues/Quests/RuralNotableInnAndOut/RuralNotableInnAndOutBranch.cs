namespace GameInterface.Services.Issues.Quests.RuralNotableInnAndOut;

/// <summary>
/// How the owner settled the land deed with the Game Host: bought it, won it, or lost at the board game.
/// </summary>
internal enum RuralNotableInnAndOutBranch : byte
{
    PaidGameHost = 1,
    WonBoardGame = 2,
    LostBoardGame = 3,
}
