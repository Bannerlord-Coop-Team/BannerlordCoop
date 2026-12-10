using GameInterface.Services.Tournaments.Data;

namespace GameInterface.Services.Tournaments.UI;

/// <summary>
/// Lets a feature open its own menu instead of the arena's tournament join, it finishes the join later with
/// <see cref="CoopTournamentCampaignBehavior.FinishRedirectedJoin"/>.
/// </summary>
internal interface IArenaJoinRedirect
{
    // townSession is null when the town has no tournament session yet
    bool TryGetRedirectMenu(TournamentSessionSnapshot townSession, out string menuId);
}
