#if DEBUG
using Autofac;
using GameInterface.Services.UI;
using GameInterface.Services.UI.MainMenuNotices;
using System;
using Xunit;

namespace GameInterface.Tests.Services.UI;

/// <summary>Covers live-test notice capture.</summary>
public class LinkOpenerTests
{
    [Fact]
    public void LiveRun_RecordsRepeatedClicksOnSelectedNotice()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule(new LinkOpenerModule(isLiveTestRun: true));
        using var container = builder.Build();
        var opener = container.Resolve<ILinkOpener>();
        var capture = Assert.IsAssignableFrom<ILiveTestLinkCapture>(opener);
        var notices = new MainMenuNoticesVM(_ => default, link => opener.Open(link.AbsoluteUri));
        var image = new Uri("https://bannerlordcoop.com/notices/vote.png");
        var vote = new Uri("https://competition.taleworlds.com/auth/steam?vote=28");
        notices.SetNotices(new[]
        {
            new MainMenuNotice("news", 1, image, "News", new Uri("https://bannerlordcoop.com/")),
            new MainMenuNotice("vote", 2, image, "Vote", vote),
        });

        notices.ExecuteNext();
        notices.ExecuteOpenLink();
        notices.ExecuteOpenLink();

        Assert.Equal(vote.AbsoluteUri, capture.LastOpenedUrl);
        Assert.Equal(2, capture.LinkOpenCount);
    }
}
#endif
