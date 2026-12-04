using Common;
using Common.Tests.Utils;
using Coop.Core.Client.Services.TroopRosters.Messages;
using Coop.Core.Server.Services.TroopRosters.Handlers;
using Coop.Tests.Mocks;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.TroopRosters.Interfaces;
using GameInterface.Services.TroopRosters.Messages;
using LiteNetLib;
using Moq;
using Serilog;
using System;
using Xunit;

namespace Coop.Tests.Server.Services.TroopRosters;

public class ServerTroopRosterHandlerTests : IDisposable
{
    private const string OwnPartyId = "recruit_own_party";
    private const string OtherPartyId = "recruit_other_party";

    private readonly TestMessageBroker broker = new();
    private readonly TestNetwork network = new();
    private readonly Mock<ILogger> logger = new();
    private readonly Mock<ITroopRosterInterface> troopRosters = new();
    private readonly TroopInfo[] troops = { new TroopInfo("recruiter", "imperial_recruit", 0) };
    private readonly NetPeer peer;
    private readonly Player requester = new Player("requester", "hero", OwnPartyId, "clan", "character");
    private readonly PlayerManager players;
    private readonly ServerTroopRosterHandler handler;

    public ServerTroopRosterHandlerTests()
    {
        var objectManager = Mock.Of<IObjectManager>();
        players = new PlayerManager(logger.Object, objectManager, new ControllerIdProvider(), Mock.Of<Common.Messaging.IMessageBroker>());
        Assert.True(players.AddPlayer(requester));
        peer = network.CreatePeer();
        Assert.True(players.TrySetPeer(requester, peer));

        handler = new ServerTroopRosterHandler(broker, network, objectManager, players, troopRosters.Object);
    }

    [Fact]
    public void RecruitmentForOwnParty_IsApplied()
    {
        Send(peer, OwnPartyId);

        troopRosters.Verify(service => service.HandleOnRecruitmentDone(OwnPartyId, troops), Times.Once());
        VerifyWarned(Times.Never());
    }

    [Fact]
    public void RecruitmentForAnotherPlayersParty_IsSkippedWithAWarning()
    {
        Send(peer, OtherPartyId);

        VerifyNotApplied();
        VerifyWarned(Times.Once());
    }

    [Fact]
    public void RecruitmentFromASenderThatIsNotAPeer_IsSkipped()
    {
        Send(this, OwnPartyId);

        VerifyNotApplied();
        VerifyWarned(Times.Once());
    }

    [Fact]
    public void RecruitmentFromAnUnregisteredPeer_IsSkipped()
    {
        // Test peers share one endpoint, and peers compare by endpoint, so give this one its own address.
        Send(network.CreatePeer("10.0.0.8"), OwnPartyId);

        VerifyNotApplied();
        VerifyWarned(Times.Once());
    }

    [Fact]
    public void RecruitmentFromAPeerReplacedByAReconnect_IsSkipped()
    {
        // The same player reconnected on a new peer, so the old one no longer speaks for their party.
        Assert.True(players.TrySetPeer(requester, network.CreatePeer("10.0.0.9")));

        Send(peer, OwnPartyId);

        VerifyNotApplied();
        VerifyWarned(Times.Once());
    }

    [Fact]
    public void SkippedCartEntries_TellTheRecruitingClient()
    {
        troopRosters.Setup(service => service.HandleOnRecruitmentDone(OwnPartyId, It.IsAny<TroopInfo[]>())).Returns(2);

        Send(peer, OwnPartyId);

        var message = Assert.Single(network.GetPeerMessagesFromType<SendInformationMessage>(peer));
        Assert.StartsWith("2 troop(s) could not be recruited", message.Text);
    }

    [Fact]
    public void FullyRecruitedCart_SendsNoMessage()
    {
        troopRosters.Setup(service => service.HandleOnRecruitmentDone(OwnPartyId, It.IsAny<TroopInfo[]>())).Returns(0);

        Send(peer, OwnPartyId);

        troopRosters.Verify(service => service.HandleOnRecruitmentDone(OwnPartyId, It.IsAny<TroopInfo[]>()), Times.Once);
        Assert.False(network.SentNetworkMessages.ContainsKey(peer.Id));
    }

    private void Send(object sender, string partyId)
    {
        broker.Publish(sender, new ClientRequestRecruitment(partyId, troops));
        GameThread.Run(() => { }, blocking: true);
    }

    private void VerifyNotApplied() =>
        troopRosters.Verify(service => service.HandleOnRecruitmentDone(It.IsAny<string>(), It.IsAny<TroopInfo[]>()), Times.Never());

    private void VerifyWarned(Times times) =>
        logger.Verify(log => log.Warning(
            "Ignoring a request for party {PartyId} from peer {PeerId}, which does not control it",
            It.IsAny<string>(), It.IsAny<int?>()), times);

    public void Dispose() => handler.Dispose();
}
