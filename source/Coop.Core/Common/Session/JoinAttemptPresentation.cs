using System;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Session;

/// <summary>
/// The wording a join attempt shows while it is in flight: loading-screen title and description,
/// the cancel button's label, and what the player is told once they cancel.
/// </summary>
public sealed class JoinAttemptPresentation
{
    public static string HostingTitle => new TextObject("{=str_coop_connection_hosting_title}Hosting Coop Server").ToString();
    public static string JoiningCampaignTitle => new TextObject("{=str_coop_connection_joining_campaign}Joining Coop Campaign").ToString();
    public static string LoadingHostCampaignTitle => new TextObject("{=str_coop_connection_loading_host_campaign}Loading Host Campaign").ToString();
    public static string ClientStoppedReason => new TextObject("{=str_coop_connection_client_stopped}Client has been stopped").ToString();
    public static string ApplyingPatchesText => new TextObject("{=str_coop_connection_applying_patches}Applying patches...").ToString();
    public static string RegisteringCampaignObjectsText => new TextObject("{=str_coop_connection_registering_campaign_objects}Registering campaign objects...").ToString();
    public static string ApplyingObjectLifetimesText => new TextObject("{=str_coop_connection_applying_object_lifetimes}Applying synced object lifetimes...").ToString();
    public static string ServerRestartingText => new TextObject("{=str_coop_connection_server_restarting}The server is restarting. Try again in a few minutes.").ToString();

    private static string JoiningTitle => new TextObject("{=str_coop_connection_connecting_title}Connecting to Coop Server").ToString();
    private static string PlayerCancelLabel => new TextObject("{=3CpNUnVl}Cancel").ToString();
    private static string PlayerCancelledNotice => new TextObject("{=str_coop_connection_attempt_cancelled}Connection attempt cancelled").ToString();

    private JoinAttemptPresentation(
        JoinIntent intent, string title, string description, string cancelLabel, string cancelledNotice)
    {
        Intent = intent;
        Title = title;
        Description = description;
        CancelLabel = cancelLabel;
        CancelledNotice = cancelledNotice;
    }

    public JoinIntent Intent { get; }
    public string Title { get; }
    public string Description { get; }
    public string CancelLabel { get; }
    public string CancelledNotice { get; }

    public static JoinAttemptPresentation For(JoinIntent intent) => intent switch
    {
        JoinIntent.PlayerDirect => new JoinAttemptPresentation(intent, JoiningTitle,
            new TextObject("{=str_coop_connection_contacting_server}Contacting the server...").ToString(), PlayerCancelLabel, PlayerCancelledNotice),

        // A tunnelled Steam join dials a local pump, so the host is named by route not by address.
        JoinIntent.PlayerSteam => new JoinAttemptPresentation(intent, JoiningTitle,
            new TextObject("{=str_coop_connection_contacting_host_steam}Contacting the host through Steam...").ToString(), PlayerCancelLabel, PlayerCancelledNotice),

        // Cancelling abandons the wait, not the server, which this instance never owns.
        JoinIntent.HostLoopback => new JoinAttemptPresentation(intent, HostingTitle,
            new TextObject("{=str_coop_connection_waiting_for_server_load}Waiting for the server to load the campaign save...").ToString(),
            new TextObject("{=str_coop_connection_stop_waiting}Stop Waiting").ToString(),
            new TextObject("{=str_coop_connection_stopped_waiting}Stopped waiting for the co-op server. Its window stays open until you close it.").ToString()),

        _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, "Unknown join intent"),
    };
}
