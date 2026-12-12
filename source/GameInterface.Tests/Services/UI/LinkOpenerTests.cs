using Autofac;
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
        var opener = new LinkOpener(isLiveTestRun: true, launches.Add);
        var builder = new ContainerBuilder();
        builder.RegisterInstance(opener).As<ILinkOpener>();
        using var menuScope = builder.Build();
        ContainerProvider.TryGetContainer(out var previousScope);
        ContainerProvider.Clear();
        ContainerProvider.SetMenuLinkOpener(menuScope.Resolve<ILinkOpener>());

        try
        {
            ClickNoticeAndCommunityLinks(opener);
            Assert.Empty(launches);
        }
        finally
        {
            ContainerProvider.SetMenuLinkOpener(null);
            ContainerProvider.SetContainer(previousScope);
        }
    }

    private static void ClickNoticeAndCommunityLinks(ILinkOpener opener)
    {
        var notices = new MainMenuNoticesVM(_ => default);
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
    }

    [Fact]
    public void NormalRun_OpensTheBrowserOnce()
    {
        var launches = new List<string>();
        var opener = new LinkOpener(isLiveTestRun: false, launches.Add);
        const string url = "https://www.patreon.com/checkout/BannerlordCoop?rid=28995946";

        opener.Open(url);

        Assert.Equal(url, Assert.Single(launches));
        Assert.Null(opener.LastOpenedUrl);
    }
}
