using System;
using GameInterface.Localization;
using TaleWorlds.Localization;

namespace Coop.Core.Common.Session;

/// <summary>
/// The wording a join attempt shows while it is in flight: loading-screen title and description,
/// the cancel button's label, and what the player is told once they cancel. Unrendered, so each
/// use renders on the game thread.
/// </summary>
public sealed class JoinAttemptPresentation
{
    private static TextObject JoiningTitle => new TextObject("{=str_coop_connection_connecting_title}Connecting to Coop Server");
    private static TextObject PlayerCancelledNotice => new TextObject("{=str_coop_connection_attempt_cancelled}Connection attempt cancelled");

    private JoinAttemptPresentation(
        JoinIntent intent, TextObject title, TextObject description, TextObject cancelLabel, TextObject cancelledNotice)
    {
        Intent = intent;
        Title = title;
        Description = description;
        CancelLabel = cancelLabel;
        CancelledNotice = cancelledNotice;
    }

    public JoinIntent Intent { get; }
    public TextObject Title { get; }
    public TextObject Description { get; }
    public TextObject CancelLabel { get; }
    public TextObject CancelledNotice { get; }

    public static JoinAttemptPresentation For(JoinIntent intent) => intent switch
    {
        JoinIntent.PlayerDirect or JoinIntent.AutoConnect => new JoinAttemptPresentation(intent, JoiningTitle,
            new TextObject("{=str_coop_connection_contacting_server}Contacting the server..."),
            SharedTexts.Cancel,
            PlayerCancelledNotice),

        // A tunnelled Steam join dials a local pump, so the host is named by route not by address.
        JoinIntent.PlayerSteam => new JoinAttemptPresentation(intent, JoiningTitle,
            new TextObject("{=str_coop_connection_contacting_host_steam}Contacting the host through Steam..."),
            SharedTexts.Cancel,
            PlayerCancelledNotice),

        // Cancelling abandons the wait, not the server, which this instance never owns.
        JoinIntent.HostLoopback => new JoinAttemptPresentation(intent, ConnectionTexts.HostingTitle,
            new TextObject("{=str_coop_connection_waiting_for_server_load}Waiting for the server to load the campaign save..."),
            new TextObject("{=str_coop_connection_stop_waiting}Stop Waiting"),
            new TextObject("{=str_coop_connection_stopped_waiting}Stopped waiting for the co-op server. Its window stays open until you close it.")),

        _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, "Unknown join intent"),
    };
}
