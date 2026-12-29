using Common;
using Common.Tests.Utils;
using Common.Util;
using Coop.Core.Client.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties;
using Coop.Core.Server.Services.MobileParties.Handlers;
using Coop.Core.Server.Services.MobileParties.Messages;
using Coop.Core.Server.Services.Settlements;
using Coop.Tests.Mocks;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Settlements.Interfaces;
using LiteNetLib;
using Moq;
using System;
using System.Diagnostics;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Server.Services.MobileParties;

/// <summary>Exercises settlement entry across campaign ticks with a controlled real-time clock.</summary>
[Collection(nameof(CampaignCurrentCollection))]
public class ServerSettlementExitEnterHandlerTests : IDisposable
{
    private readonly Campaign previousCampaign = Campaign.Current;
    private readonly TestMessageBroker broker = new();
    private readonly TestNetwork network = new();
    private readonly Mock<ISettlementInterface> settlements = new();
    private readonly Mock<ISettlementEncounterDistanceValidator> distance = new();
    private readonly MobileParty party = ObjectHelper.SkipConstructor<MobileParty>();
    private readonly Settlement town = ObjectHelper.SkipConstructor<Settlement>();
    private readonly NetPeer peer;
    private readonly ServerSettlementExitEnterHandler handler;
    private long now;

    public ServerSettlementExitEnterHandlerTests()
    {
        peer = network.CreatePeer();
        party.IsActive = true;
        party.Party = ObjectHelper.SkipConstructor<PartyBase>();
        party._defaultBehavior = AiBehavior.GoToSettlement;
        party._targetSettlement = town;
        party.PartyMoveMode = MoveModeType.Point;
        party._position = new CampaignVec2(Vec2.Zero, true);
        party.MoveTargetPoint = new CampaignVec2(new Vec2(1f, 0f), true);

        var player = new Player("requester", "hero", "party", "clan", "character");
        var players = new Mock<IPlayerManager>();
        players.Setup(manager => manager.TryGetPlayer(peer, out player)).Returns(true);
        players.Setup(manager => manager.TryGetCurrentPlayer(peer, out player)).Returns(true);
        players.Setup(manager => manager.IsConnected(player)).Returns(true);

        var objects = new Mock<IObjectManager>();
        var controlled = party;
        var target = town;
        uint handle = 1;
        objects.Setup(manager => manager.TryGetObject("party", out controlled)).Returns(true);
        objects.Setup(manager => manager.TryGetHandle(party, out handle)).Returns(true);
        objects.Setup(manager => manager.TryGetObjectWithLogging(1u, out controlled)).Returns(true);
        objects.Setup(manager => manager.TryGetObjectWithLogging(2u, out target)).Returns(true);

        string tooFar = SettlementEncounterDistanceValidator.TooFar;
        distance.Setup(validator => validator.TryValidate(party, town, out tooFar)).Returns(false);
        handler = new ServerSettlementExitEnterHandler(broker, network, objects.Object, players.Object,
            settlements.Object, Mock.Of<IKingdomCreationSettlementTracker>(), distance.Object,
            Mock.Of<ISettlementRejectionMessageTracker>()) { Timestamp = () => now };
        Campaign.Current = ObjectHelper.SkipConstructor<Campaign>();
    }

    public void Dispose()
    {
        Campaign.Current = previousCampaign;
        handler.Dispose();
        broker.Dispose();
    }

    [Fact]
    public void PartyReachesGate_EntersAndReceivesOneApprovalWithoutCorrection()
    {
        var observer = network.CreatePeer();
        RequestEntry();
        Tick(Stopwatch.Frequency / 4);
        Assert.Empty(network.SentNetworkMessages);

        party._position = party.MoveTargetPoint;
        AllowDistance();
        Tick(Stopwatch.Frequency / 2);
        Tick(Stopwatch.Frequency);

        Assert.IsType<NetworkStartSettlementEncounter>(Assert.Single(network.GetPeerMessages(peer)));
        Assert.IsType<NetworkPartyEnterSettlement>(Assert.Single(network.GetPeerMessages(observer)));
        settlements.Verify(service => service.PartyEnterSettlement(party, town), Times.Once);
        settlements.Verify(service => service.CorrectPartyPosition(party), Times.Never);
    }

    [Fact]
    public void DeadlineReached_RejectsPartyStillOutOfRange()
    {
        RequestEntry();
        Tick(Stopwatch.Frequency - 1);
        Assert.Empty(network.SentNetworkMessages);

        Tick(Stopwatch.Frequency);

        AssertRejected();
    }

    [Fact]
    public void FirstTickAfterDeadline_ApprovesPartyNowInRange()
    {
        RequestEntry();
        party._position = party.MoveTargetPoint;
        AllowDistance();
        Tick(2 * Stopwatch.Frequency);

        Assert.IsType<NetworkStartSettlementEncounter>(Assert.Single(network.GetPeerMessages(peer)));
        settlements.Verify(service => service.PartyEnterSettlement(party, town), Times.Once);
        settlements.Verify(service => service.CorrectPartyPosition(party), Times.Never);
    }

    [Fact]
    public void TargetChangesInRange_RejectsTheOldDestination()
    {
        RequestEntry();
        party._targetSettlement = ObjectHelper.SkipConstructor<Settlement>();
        AllowDistance();
        Tick(Stopwatch.Frequency / 2);

        AssertRejected();
    }

    [Fact]
    public void PartyParkedWhileWaiting_RejectsSoTheClientCanAskAgain()
    {
        RequestEntry();
        party.IsActive = false;
        Tick(Stopwatch.Frequency / 4);
        Tick(Stopwatch.Frequency / 2);

        Assert.IsType<NetworkSettlementEncounterRejected>(Assert.Single(network.GetPeerMessages(peer)));
        settlements.Verify(service => service.CorrectPartyPosition(party), Times.Never);
        settlements.Verify(service => service.PartyEnterSettlement(party, town), Times.Never);
    }

    private void RequestEntry()
    {
        broker.Publish(peer, new NetworkRequestStartSettlementEncounter(1, 2));
        GameThread.Run(() => { }, blocking: true);
        Assert.Empty(network.SentNetworkMessages);
        settlements.Verify(service => service.CorrectPartyPosition(party), Times.Never);
    }

    private void AllowDistance()
    {
        string inRange = null!;
        distance.Setup(validator => validator.TryValidate(party, town, out inRange)).Returns(true);
    }

    private void Tick(long timestamp)
    {
        now = timestamp;
        GameThread.Run(() => broker.Publish(this, new CampaignTick()), blocking: true);
    }

    private void AssertRejected()
    {
        Assert.IsType<NetworkSettlementEncounterRejected>(Assert.Single(network.GetPeerMessages(peer)));
        settlements.Verify(service => service.CorrectPartyPosition(party), Times.Once);
        settlements.Verify(service => service.PartyEnterSettlement(party, town), Times.Never);
    }
}
