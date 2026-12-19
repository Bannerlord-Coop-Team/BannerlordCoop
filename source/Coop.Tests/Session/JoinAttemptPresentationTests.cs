using Coop.Core.Common.Session;
using System;
using Xunit;

namespace Coop.Tests.Session;

public class JoinAttemptPresentationTests
{
    [Fact]
    public void For_DirectJoin_DoesNotExposeTheServerEndpoint()
    {
        var presentation = JoinAttemptPresentation.For(JoinIntent.PlayerDirect);

        Assert.Equal("Contacting the server...", presentation.Description.ToString());
        Assert.Equal("Cancel", presentation.CancelLabel.ToString());
    }

    [Fact]
    public void For_SteamJoin_DescribesTheSteamRoute()
    {
        var presentation = JoinAttemptPresentation.For(JoinIntent.PlayerSteam);

        Assert.Equal("Contacting the host through Steam...", presentation.Description.ToString());
    }

    [Fact]
    public void For_HostLoopback_SaysTheServerOutlivesTheCancelledWait()
    {
        var presentation = JoinAttemptPresentation.For(JoinIntent.HostLoopback);

        Assert.Contains("stays open", presentation.CancelledNotice.ToString());
        Assert.NotEqual("Cancel", presentation.CancelLabel.ToString());
    }

    [Fact]
    public void For_PlayerJoins_KeepTheTitleThePostConnectStatesUse()
    {
        // MainMenuState shows this title once connected; matching it means the heading does not
        // change under the player when the handshake lands.
        Assert.Equal("Connecting to Coop Server",
            JoinAttemptPresentation.For(JoinIntent.PlayerDirect).Title.ToString());
        Assert.Equal("Connecting to Coop Server",
            JoinAttemptPresentation.For(JoinIntent.PlayerSteam).Title.ToString());
    }

    [Fact]
    public void For_EveryDefinedIntent_ProvidesCompleteCopy()
    {
        foreach (JoinIntent intent in Enum.GetValues(typeof(JoinIntent)))
        {
            var presentation = JoinAttemptPresentation.For(intent);

            Assert.False(string.IsNullOrWhiteSpace(presentation.Title.ToString()), $"{intent} title");
            Assert.False(string.IsNullOrWhiteSpace(presentation.Description.ToString()), $"{intent} description");
            Assert.False(string.IsNullOrWhiteSpace(presentation.CancelLabel.ToString()), $"{intent} cancel label");
            Assert.False(string.IsNullOrWhiteSpace(presentation.CancelledNotice.ToString()), $"{intent} notice");
        }
    }
}
