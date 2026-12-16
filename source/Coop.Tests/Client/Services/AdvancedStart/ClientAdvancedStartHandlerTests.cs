using Coop.Core.Server.Connections.Messages;
using GameInterface.Services.GameDebug.Messages;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Client.Services.AdvancedStart;

public class ClientAdvancedStartHandlerTests
{
    private readonly ClientTestComponent clientComponent;

    public ClientAdvancedStartHandlerTests(ITestOutputHelper output)
    {
        clientComponent = new ClientTestComponent(output);
    }

    [Fact]
    public void NetworkAdvancedStartNotApplied_TellsThePlayer()
    {
        clientComponent.TestMessageBroker.Publish(this, new NetworkAdvancedStartNotApplied());

        var notice = Assert.Single(clientComponent.TestMessageBroker.GetMessagesFromType<ShowLocalizedInformation>());
        Assert.Contains("couldn't be applied", notice.Text.ToString());
    }
}
