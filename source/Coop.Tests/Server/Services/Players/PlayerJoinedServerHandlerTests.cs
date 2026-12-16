using Common;
using Common.Tests.Utils;
using Coop.Api;
using Coop.Core.Server.Connections.Messages;
using Coop.Core.Server.Services.Players.Handlers;
using Coop.Tests.Mocks;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using Moq;
using Xunit;

namespace Coop.Tests.Server.Services.Players;

public class PlayerJoinedServerHandlerTests
{
    [Fact]
    public void CampaignSynchronization_PublishesPlayerJoinedFromThePeerWithItsHero()
    {
        var peer = new TestNetwork().CreatePeer();
        var player = new Player("PlayerOne", "Hero_One", "Party_One", "Clan_One", "Character_One");
        var playerManager = new Mock<IPlayerManager>();
        playerManager.Setup(manager => manager.TryGetCurrentPlayer(peer, out player)).Returns(true);

        var broker = new TestMessageBroker();
        object? joinedFrom = null;
        broker.Subscribe<PlayerJoined>(payload => joinedFrom = payload.Who);
        using var handler = new PlayerJoinedServerHandler(broker, playerManager.Object);

        broker.Publish(this, new PlayerCampaignSynchronized(peer));
        GameThread.Run(() => { }, blocking: true);

        var joined = Assert.Single(broker.GetMessagesFromType<PlayerJoined>());
        Assert.Same(peer, joinedFrom);
        Assert.Equal(player.HeroId, joined.HeroId);
    }
}
