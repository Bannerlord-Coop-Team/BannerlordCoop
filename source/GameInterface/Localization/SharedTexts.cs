using TaleWorlds.Localization;

namespace GameInterface.Localization;

/// <summary>
/// Player-facing strings shown from more than one place, defined once so every use shares one id.
/// </summary>
public static class SharedTexts
{
    public static string Cancel => new TextObject("{=3CpNUnVl}Cancel").ToString();
    public static string Join => new TextObject("{=es0Y3Bxc}Join").ToString();
    public static string Allow => new TextObject("{=str_coop_common_allow}Allow").ToString();
    public static string Close => new TextObject("{=yQtzabbe}Close").ToString();
    public static string Continue => new TextObject("{=DM6luo3c}Continue").ToString();
    public static string Credits => new TextObject("{=ODQmOrIw}Credits").ToString();
    public static string Discord => new TextObject("{=str_coop_common_discord}Discord").ToString();
    public static string Donate => new TextObject("{=str_coop_common_donate}Donate").ToString();
    public static string JoinCommunity => new TextObject("{=str_coop_common_join_community}Join the Community").ToString();
    public static string NoThanks => new TextObject("{=str_coop_common_no_thanks}No thanks").ToString();
    public static string RentServer => new TextObject("{=str_coop_common_rent_server}Rent a Server").ToString();
    public static string AnotherPlayer => new TextObject("{=str_coop_interaction_another_player}Another player").ToString();
    public static TextObject JoinSandbox => new TextObject("{=str_coop_menu_join_sandbox}Join Co-op Sandbox");
    public static TextObject CoopOptionsHeader => new TextObject("{=str_coop_options_header}Coop Options");
    public static TextObject ReportBug => new TextObject("{=str_coop_bugreport_report_bug}Report Coop Bug");

    public static string HostingTitle => new TextObject("{=str_coop_connection_hosting_title}Hosting Coop Server").ToString();
    public static string JoiningCampaignTitle => new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign").ToString();
    public static string LoadingHostCampaignTitle => new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString();
    public static string ClientStoppedReason => new TextObject("{=str_coop_connection_client_stopped}Client has been stopped").ToString();
    public static string ApplyingPatches => new TextObject("{=str_coop_connection_applying_patches}Applying patches...").ToString();
    public static string RegisteringCampaignObjects => new TextObject("{=str_coop_connection_registering_campaign_objects}Registering campaign objects...").ToString();
    public static string ApplyingObjectLifetimes => new TextObject("{=str_coop_connection_applying_object_lifetimes}Applying synced object lifetimes...").ToString();
    public static TextObject ServerRestarting => new TextObject("{=str_coop_connection_server_restarting}The server is restarting. Try again in a few minutes.");

    public static string ServerPasswordTitle => new TextObject("{=str_coop_session_password_title}Server Password").ToString();
    public static string VillageNothingLeftToGive => new TextObject("{=str_coop_village_nothing_left_to_give}The village has nothing left to give.").ToString();

    public static string AwaitingProposalFrom(string playerName) =>
        new TextObject("{=str_coop_interaction_awaiting_proposal}Awaiting proposal from {PLAYER_NAME}...")
            .SetTextVariable("PLAYER_NAME", playerName)
            .ToString();

    public static string PasswordTooLong(int maxLength) =>
        new TextObject("{=str_coop_session_password_too_long}Password cannot exceed {MAX_LENGTH} characters")
            .SetTextVariable("MAX_LENGTH", maxLength)
            .ToString();
}
