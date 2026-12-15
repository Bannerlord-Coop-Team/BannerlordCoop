using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Player-to-player interaction text used from more than one place. Unrendered, so each caller renders on the game thread.
/// </summary>
public static class PlayerInteractionTexts
{
    private static TextObject AnotherPlayer => new TextObject("{=str_coop_interaction_another_player}Another player");
    private static TextObject TheOtherPlayer => new TextObject("{=str_coop_interaction_the_other_player}the other player");

    public static TextObject Title => new TextObject("{=str_coop_interaction_title}Interaction");

    public static TextObject PlayerNameOrFallback(string name) => NameOrFallback(name, AnotherPlayer);

    /// <summary>The name, or a lowercase fallback for use mid-sentence.</summary>
    public static TextObject OtherPlayerNameOrFallback(string name) => NameOrFallback(name, TheOtherPlayer);

    public static TextObject AwaitingProposalFrom(TextObject playerName) =>
        new TextObject("{=str_coop_interaction_awaiting_proposal}Awaiting proposal from {PLAYER_NAME}...")
            .SetTextVariable("PLAYER_NAME", playerName);

    private static TextObject NameOrFallback(string name, TextObject fallback) =>
        string.IsNullOrEmpty(name) ? fallback : LiteralText.From(name);
}
