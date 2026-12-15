using GameInterface.Services.Players.Handlers;
using Xunit;

namespace GameInterface.Tests.Services.Players;

public class PlayerDeletionDenialTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void DescribeDenial_WithoutServerReason_UsesTheFallbackForBoth(string serverReason)
    {
        var (shown, eventReason) = PlayerDeletionHandler.DescribeDenial(serverReason);

        Assert.Equal("[DeletePlayer] The server denied the delete request.", shown.ToString());
        Assert.Equal("The server denied the delete request.", eventReason);
    }

    [Fact]
    public void DescribeDenial_WithServerReason_ShowsItLiterallyAndPassesItRaw()
    {
        var (shown, eventReason) = PlayerDeletionHandler.DescribeDenial("Hero {busy}");

        Assert.Equal("[DeletePlayer] Hero (busy)", shown.ToString());
        Assert.Equal("Hero {busy}", eventReason);
    }
}
