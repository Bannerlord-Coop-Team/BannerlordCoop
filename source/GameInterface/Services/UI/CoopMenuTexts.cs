using GameInterface.Localization;
using TaleWorlds.Localization;

namespace GameInterface.Services.UI;

/// <summary>
/// Coop menu and session text used from more than one place. Unrendered, so each caller renders on the game thread.
/// </summary>
public static class CoopMenuTexts
{
    public static TextObject JoinSandbox => new TextObject("{=str_coop_menu_join_sandbox}Join Co-op Sandbox");
    public static TextObject Discord => new TextObject("{=str_coop_menu_discord}Discord");
    public static TextObject Donate => new TextObject("{=str_coop_menu_donate}Donate");
    public static TextObject JoinCommunity => new TextObject("{=str_coop_menu_join_community}Join the Community");
    public static TextObject RentServer => new TextObject("{=str_coop_menu_rent_server}Rent a Server");
    public static TextObject CoopOptionsHeader => new TextObject("{=str_coop_menu_options_header}Coop Options");
    public static TextObject ReportBug => new TextObject("{=str_coop_menu_report_bug}Report Coop Bug");
    public static TextObject InviteOverlayUnavailable => new TextObject(
        "{=str_coop_menu_invite_overlay_unavailable}" +
        "Steam overlay unavailable; friends can right-click you in the Steam friends list and choose Join Game");

    public static TextObject NoPassword => new TextObject("{=str_coop_connect_no_password}No password");
    public static TextObject PasswordRequired => new TextObject("{=str_coop_connect_password_required}Password required");
    public static TextObject ServerPasswordTitle => new TextObject("{=str_coop_session_password_title}Server Password");

    public static TextObject PasswordTooLong(int maxLength) =>
        new TextObject("{=str_coop_session_password_too_long}Password cannot exceed {MAX_LENGTH} characters")
            .SetTextVariable("MAX_LENGTH", maxLength);

    /// <summary>The entered host name has no address; <paramref name="error"/> is the system's own message.</summary>
    public static TextObject AddressNotResolved(string error) =>
        new TextObject("{=str_coop_connect_resolve_failed_error}ERROR: The connection address could not be resolved: {ERROR}")
            .SetTextVariable("ERROR", LiteralText.From(error));
}
