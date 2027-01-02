namespace GameInterface.Services.Tournaments.UI;

/// <summary>
/// Lets a feature open its own menu instead of the arena's tournament join, it finishes the join later with
/// <see cref="CoopTournamentCampaignBehavior.FinishRedirectedJoin"/>.
/// </summary>
internal interface IArenaJoinRedirect
{
    // Only asked when the player can join, not when they can only watch
    bool TryGetRedirectMenu(out string menuId);
}
