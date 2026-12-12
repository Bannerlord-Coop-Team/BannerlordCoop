using Autofac;
using E2E.Tests.Environment;
using GameInterface.Services.UI;
using GameInterface.Services.UI.Donate;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.UI;

public class LinkOpenerTests : E2ETestEnvironment
{
    public LinkOpenerTests(ITestOutputHelper output)
        : base(output, configureDependencies: builder => builder.RegisterModule(new LinkOpenerModule(isLiveTestRun: true)))
    {
    }

    [Fact]
    public void CommunityClicksAreCapturedByTheirOwnClient()
    {
        var clients = Clients.ToArray();
        clients[0].Call(CommunityLinks.OpenDiscord);
        clients[1].Call(CommunityLinks.OpenRentServer);

        var captures = clients.Select(client => client.Resolve<ILinkOpener>())
            .Select(opener => (opener.LastOpenedUrl, opener.LinkOpenCount)).ToArray();
        Assert.Equal(new[]
        {
            ("https://discord.gg/ngC4RVb", 1),
            ("https://www.patreon.com/checkout/BannerlordCoop?rid=28995946", 1),
        }, captures);
    }
}
