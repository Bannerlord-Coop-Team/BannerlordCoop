using Common.Messaging;
using GameInterface.Services.UI;
using GameInterface.Services.UI.Donate;
using GameInterface.Services.UI.MainMenuNotices;
using GameInterface.Tests.Services.LiveTesting;
using System;
using System.Collections.Generic;
using Xunit;

namespace GameInterface.Tests.Services.UI;

/// <summary>Exercises menu clicks with a fake browser so tests never launch a desktop application.</summary>
[Collection(nameof(GauntletAutomationCollection))]
public class LinkOpenerTests
{
    [Fact]
    public void LiveRun_RecordsSelectedNoticeAndCommunityClicksWithoutOpeningBrowser()
    {
        var launches = new List<string>();
        using var opener = new LinkOpener(MessageBroker.Instance, isLiveTestRun: true, launches.Add);
        var notices = new MainMenuNoticesVM(_ => default, MessageBroker.Instance);
        var image = new Uri("https://bannerlordcoop.com/notices/vote.png");
        var vote = new Uri("https://competition.taleworlds.com/auth/steam?vote=28");
        notices.SetNotices(new[]
        {
            new MainMenuNotice("news", 1, image, "News", new Uri("https://bannerlordcoop.com/")),
            new MainMenuNotice("vote", 2, image, "Vote", vote),
        });

        notices.ExecuteNext();
        notices.ExecuteOpenLink();
        Assert.Equal(vote.AbsoluteUri, opener.LastOpenedUrl);
        Assert.Equal(1, opener.LinkOpenCount);

        CommunityLinks.OpenDiscord();
        Assert.Equal("https://discord.gg/ngC4RVb", opener.LastOpenedUrl);
        var popup = new DonatePopupVM(() => { });
        popup.ActionBuyMeACoffee();
        popup.ActionBuyMeACoffee();
        Assert.Equal("https://buymeacoffee.com/bannerlordcoop", opener.LastOpenedUrl);
        Assert.Equal(4, opener.LinkOpenCount);
        Assert.Empty(launches);
    }

    [Fact]
    public void NormalRun_OpensTheBrowserOnceAndStopsListeningOnUnload()
    {
        var launches = new List<string>();
        using (var opener = new LinkOpener(MessageBroker.Instance, isLiveTestRun: false, launches.Add))
        {
            CommunityLinks.OpenRentServer();
            Assert.Null(opener.LastOpenedUrl);
        }

        CommunityLinks.OpenDiscord();
        Assert.Equal("https://www.patreon.com/checkout/BannerlordCoop?rid=28995946", Assert.Single(launches));
    }
}
