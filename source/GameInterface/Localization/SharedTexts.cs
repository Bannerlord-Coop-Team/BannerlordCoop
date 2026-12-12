using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Player-facing strings shown from more than one place, defined once so every use shares one id.
/// </summary>
public static class SharedTexts
{
    public static string Allow => new TextObject("{=str_coop_common_allow}Allow").ToString();
    public static string Close => new TextObject("{=str_coop_common_close}Close").ToString();
    public static string Continue => new TextObject("{=str_coop_common_continue}Continue").ToString();
    public static string Credits => new TextObject("{=str_coop_common_credits}Credits").ToString();
    public static string Discord => new TextObject("{=str_coop_common_discord}Discord").ToString();
    public static string Donate => new TextObject("{=str_coop_common_donate}Donate").ToString();
    public static string JoinCommunity => new TextObject("{=str_coop_common_join_community}Join the Community").ToString();
    public static string NoThanks => new TextObject("{=str_coop_common_no_thanks}No thanks").ToString();
    public static string RentServer => new TextObject("{=str_coop_common_rent_server}Rent a Server").ToString();
    public static string AnotherPlayer => new TextObject("{=str_coop_interaction_another_player}Another player").ToString();
    public static TextObject JoinSandbox => new TextObject("{=str_coop_menu_join_sandbox}Join Co-op Sandbox");
    public static string ServerPasswordTitle => new TextObject("{=str_coop_session_password_title}Server Password").ToString();
    public static string VillageNothingLeftToGive => new TextObject("{=str_coop_village_nothing_left_to_give}The village has nothing left to give.").ToString();

    public static string PasswordTooLong(int maxLength) =>
        new TextObject("{=str_coop_session_password_too_long}Password cannot exceed {MAX_LENGTH} characters")
            .SetTextVariable("MAX_LENGTH", maxLength)
            .ToString();
}
