using Coop.Api.Messaging;
using E2E.Tests.Environment;
using E2E.Tests.Util;
using GameInterface.Services.MobileParties.Messages.Behavior;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MobileParties;

/// <summary>Covers the client menu refresh that follows every forced position on the main party, here one that changes the sea state.</summary>
public class ForcedPositionMenuRefreshTests : IDisposable
{
    private static readonly Vec2 ForcedPosition = new Vec2(40f, 50f);

    private readonly E2ETestEnvironment environment;

    /// <summary>Builds a fresh server and client environment per test.</summary>
    public ForcedPositionMenuRefreshTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
    }

    /// <summary>Tears down the environment built for the test.</summary>
    public void Dispose()
    {
        environment.Dispose();
    }

    /// <summary>A bound menu refreshes its options when the server forces the main party to sea.</summary>
    [Fact]
    public void ForcedSeaStateChange_BoundMenu_RefreshesOptions()
    {
        var server = environment.Server;
        var client = environment.Clients.First();
        var partyId = environment.CreateRegisteredObject<MobileParty>();
        var handler = new Mock<IMenuContextHandler>();

        client.Call(() =>
        {
            var party = client.GetRegisteredObject<MobileParty>(partyId);
            Assert.False(party.IsCurrentlyAtSea);
            MainPartyMenu.Open(party, handler.Object);
        });

        // The same publish the server's port entry makes, here sending the party to sea
        server.Call(() =>
        {
            var party = server.GetRegisteredObject<MobileParty>(partyId);
            party.Position = new CampaignVec2(ForcedPosition, isOnLand: false);
            server.Resolve<IMessageBroker>().Publish(this, new PartyBehaviorChangeAttempted(party, forcePosition: true, isCurrentlyAtSea: true));
        });
        environment.FlushCoalescer();
        client.PumpGameThread();

        client.Call(() =>
        {
            var party = client.GetRegisteredObject<MobileParty>(partyId);
            Assert.True(party.IsCurrentlyAtSea);
            Assert.Equal(ForcedPosition, party.Position.ToVec2());
        });
        handler.Verify(h => h.OnMenuRefresh(), Times.Once);
    }
}
