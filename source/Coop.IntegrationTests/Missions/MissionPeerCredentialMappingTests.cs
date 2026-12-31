using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Data;
using Common.Network.Session;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Server.Services.Instances;
using Coop.IntegrationTests.Kingdoms;
using GameInterface.Services.Entity;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions.Messages;
using Missions.Services.Network;
using Moq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Coop.IntegrationTests.Missions;

// Timed socket callbacks must not compete with parallel container construction.
[Collection(KingdomSyncGameThreadCollection.Name)]
public class MissionPeerCredentialMappingTests
{
    private const string InstanceId = "battle-instance";
    private static readonly ConstructorInfo PeerConstructor = typeof(NetPeer).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        new[] { typeof(NetManager), typeof(IPEndPoint), typeof(int) },
        modifiers: null)!;

    [Fact]
    public void OpaqueNatAuthorization_IntroducesBothClientsWithTheirMembershipCredentials()
    {
        using var introducer = new NatIntroductionFixture();
        using var first = new Fixture(controllerId: "first", isTunneled: false,
            rendezvousEndpoint: introducer.Endpoint);
        using var second = new Fixture(controllerId: "second", isTunneled: false,
            rendezvousEndpoint: introducer.Endpoint);
        first.StartForManualPolling();
        second.StartForManualPolling();
        Assert.Empty(first.IntroductionRequests);
        Assert.Empty(second.IntroductionRequests);
        Assert.True(introducer.Manager.TryEnterMission(introducer.FirstPeer, "first", InstanceId, out var firstEntry));
        first.IssueLocalCredential(firstEntry.PeerCredential);
        var firstToken = introducer.Authorize(first, introducer.FirstPeer, "first");
        introducer.PollUntil(() => introducer.ReceivedTokens.Count == 1, first, second);

        Assert.True(introducer.Manager.TryEnterMission(introducer.SecondPeer, "second", InstanceId, out var secondEntry));
        second.IssueLocalCredential(secondEntry.PeerCredential);
        first.Announce("second", steamId: 0, secondEntry.PeerCredential);
        second.Announce("first", steamId: 0, firstEntry.PeerCredential);
        var secondToken = introducer.Authorize(second, introducer.SecondPeer, "second");
        introducer.PollUntil(() => first.MappedPeers.Count == 1 && second.MappedPeers.Count == 1, first, second);

        Assert.Equal(new[] { firstToken, secondToken }, introducer.ReceivedTokens);
        Assert.All(introducer.ReceivedTokens, token => Assert.True(Guid.TryParseExact(token, "N", out _)));
        var firstRoute = Assert.Single(first.MappedPeers);
        var secondRoute = Assert.Single(second.MappedPeers);
        Assert.Equal("second", firstRoute.Value);
        Assert.Equal("first", secondRoute.Value);
        Assert.Equal(secondEntry.PeerCredential, first.GetPeerCredential(firstRoute.Key));
        Assert.Equal(firstEntry.PeerCredential, second.GetPeerCredential(secondRoute.Key));
        first.MissionContext.Verify(context => context.MapPeer("second", firstRoute.Key), Times.Once);
        second.MissionContext.Verify(context => context.MapPeer("first", secondRoute.Key), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SupersededIntroductionAuthorization_CannotConsumeTheCurrentRequest(bool reenter)
    {
        using var introducer = new NatIntroductionFixture();
        using var fixture = new Fixture(controllerId: "first", isTunneled: false,
            rendezvousEndpoint: introducer.Endpoint);
        fixture.StartForManualPolling();
        Assert.True(introducer.Manager.TryEnterMission(introducer.FirstPeer, "first", InstanceId, out var entry));
        fixture.IssueLocalCredential(entry.PeerCredential);
        var oldRequest = Assert.Single(fixture.IntroductionRequests);
        Assert.True(introducer.Manager.TryAuthorizeIntroduction(
            introducer.FirstPeer, "first", InstanceId, oldRequest.RequestId, out var oldToken));

        if (reenter)
        {
            fixture.Client.DisconnectPeers();
            Assert.True(introducer.Manager.TryLeaveMission(introducer.FirstPeer, "first", InstanceId, out _));
            fixture.Client.ConnectToInstance(InstanceId);
            Assert.True(introducer.Manager.TryEnterMission(introducer.FirstPeer, "first", InstanceId, out entry));
        }
        else
        {
            Assert.True(introducer.Manager.TryEnterMission(introducer.SecondPeer, "first", InstanceId, out _));
            Assert.True(introducer.Manager.TryEnterMission(introducer.FirstPeer, "first", InstanceId, out entry));
        }
        fixture.IssueLocalCredential(entry.PeerCredential);
        Assert.Equal(2, fixture.IntroductionRequests.Count);
        var currentRequest = fixture.IntroductionRequests[1];
        Assert.NotEqual(oldRequest.RequestId, currentRequest.RequestId);

        fixture.AuthorizeIntroduction(oldRequest, oldToken);
        Assert.Equal(currentRequest.RequestId, fixture.IntroductionRequestId);
        var currentToken = introducer.Authorize(fixture, introducer.FirstPeer, "first");
        Assert.Equal(Guid.Empty, fixture.IntroductionRequestId);
        fixture.AuthorizeIntroduction(currentRequest, currentToken);
        introducer.PollUntil(() => introducer.ReceivedTokens.Count > 0, fixture);

        Assert.Equal(currentToken, Assert.Single(introducer.ReceivedTokens));
        fixture.IssueLocalCredential(entry.PeerCredential);
        Assert.Equal(2, fixture.IntroductionRequests.Count);
    }

    [Fact]
    public void ConnectionRequestWithMismatchedCredential_IsRejected()
    {
        using var fixture = new Fixture(startNetwork: true);
        fixture.Announce("direct-host", steamId: 0, Guid.NewGuid());

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, Guid.NewGuid()),
            expectConnected: false);

        fixture.MissionContext.Verify(
            context => context.MapPeer(It.IsAny<string>(), It.IsAny<NetPeer>()),
            Times.Never);
        Assert.Empty(fixture.PendingPeers);
    }

    [Fact]
    public void ConnectionRequestWithMatchingCredential_MapsPeer()
    {
        using var fixture = new Fixture(startNetwork: true);
        var credential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, credential);

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, credential),
            expectConnected: true);

        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Once);
    }

    [Fact]
    public void RouteHealth_SteamPeerUsesSteamCountersAndDirectPeerUsesLiteNetRoundTrip()
    {
        using var fixture = new Fixture();
        var steamHealth = new RouteHealth(1900, 0.5f, 100);
        fixture.SteamBridge
            .Setup(bridge => bridge.TryGetRouteHealth(9001, out steamHealth))
            .Returns(true);
        NetPeer steamPeer = fixture.TrackPending("steam-peer", Guid.NewGuid(), actualSteamId: 9001);
        NetPeer directPeer = fixture.TrackPending("direct-peer", Guid.NewGuid(), actualSteamId: 0);
        fixture.MissionContext.Setup(context => context.TryGetPeer("steam-peer", out steamPeer)).Returns(true);
        fixture.MissionContext.Setup(context => context.TryGetPeer("direct-peer", out directPeer)).Returns(true);

        Assert.True(fixture.Client.TryGetRouteHealth("steam-peer", out RouteHealth bridged));
        Assert.Equal(1900, bridged.RoundTripMilliseconds);
        Assert.Equal(0.5f, bridged.Quality);
        Assert.Equal(100, bridged.QueuedBytes);

        Assert.True(fixture.Client.TryGetRouteHealth("direct-peer", out RouteHealth direct));
        Assert.Equal(directPeer.RoundTripTime, direct.RoundTripMilliseconds);
        Assert.Equal(RouteHealth.UnknownQuality, direct.Quality);

        Assert.False(fixture.Client.TryGetRouteHealth("relay-peer", out _));
    }

    [Fact]
    public void AuthenticatedSteamReplacement_WaitsForRotatedAnnouncementThenMaps()
    {
        using var fixture = new Fixture(startNetwork: true, authenticatedSteamId: 9001);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("steam-peer", steamId: 9001, oldCredential);
        var oldPeer = fixture.TrackPending("steam-peer", oldCredential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(oldPeer);

        fixture.ConnectFromRemote(
            new ConnectionToken("steam-peer", InstanceId, replacementCredential),
            expectConnected: true,
            afterConnected: () =>
            {
                fixture.MissionContext.Verify(
                    context => context.MapPeer("steam-peer", It.IsAny<NetPeer>()),
                    Times.Once);
                fixture.Announce("steam-peer", steamId: 9001, replacementCredential);
            },
            expectedMapInvocations: 2);

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("steam-peer", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void AuthenticatedSteamReplacementAfterOldRouteDisconnect_WaitsForRotatedAnnouncement()
    {
        using var fixture = new Fixture(startNetwork: true, authenticatedSteamId: 9001);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("steam-peer", steamId: 9001, oldCredential);
        var oldPeer = fixture.TrackPending("steam-peer", oldCredential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.Client.OnPeerDisconnected(oldPeer, default);

        fixture.ConnectFromRemote(
            new ConnectionToken("steam-peer", InstanceId, replacementCredential),
            expectConnected: true,
            afterConnected: () =>
            {
                fixture.MissionContext.Verify(
                    context => context.MapPeer("steam-peer", It.IsAny<NetPeer>()),
                    Times.Once);
                fixture.Announce("steam-peer", steamId: 9001, replacementCredential);
            },
            expectedMapInvocations: 2);

        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("steam-peer", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void ZeroSteamIdAnnouncementDisconnect_ClosesAuthenticatedSteamTunnel()
    {
        using var fixture = new Fixture();
        var credential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, credential);
        var peer = fixture.TrackPending("direct-host", credential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(peer);

        fixture.Client.OnPeerDisconnected(peer, default);

        fixture.SteamBridge.Verify(bridge => bridge.Disconnect(9001), Times.Once);
        fixture.MissionContext.Verify(context => context.RemovePeer(peer), Times.Once);
    }

    [Fact]
    public void ZeroSteamIdAnnouncementSteamDisconnect_RemovesAuthenticatedRoute()
    {
        using var fixture = new Fixture();
        var credential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, credential);
        var peer = fixture.TrackPending("direct-host", credential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(peer);

        fixture.SteamBridge.Raise(bridge => bridge.PeerDisconnected += null, 9001UL);

        Assert.DoesNotContain(peer, fixture.MappedPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(peer), Times.Once);
    }

    [Fact]
    public void ZeroSteamIdAnnouncementDeparture_ClosesAuthenticatedSteamTunnel()
    {
        using var fixture = new Fixture();
        var credential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, credential);
        var peer = fixture.TrackPending("direct-host", credential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(peer);

        fixture.Depart("direct-host");

        fixture.SteamBridge.Verify(bridge => bridge.Disconnect(9001), Times.Once);
        Assert.DoesNotContain(peer, fixture.MappedPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(peer), Times.Once);
    }

    [Fact]
    public void OldRouteDisconnectDuringAuthenticatedReplacement_KeepsSharedSteamTunnel()
    {
        using var fixture = new Fixture(startNetwork: true, authenticatedSteamId: 9001);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(oldPeer);

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, replacementCredential),
            expectConnected: true,
            afterConnected: () =>
            {
                fixture.Client.OnPeerDisconnected(oldPeer, default);
                fixture.SteamBridge.Verify(bridge => bridge.Disconnect(9001), Times.Never);
                fixture.Announce("direct-host", steamId: 0, replacementCredential);
            },
            expectedMapInvocations: 2);
    }

    [Fact]
    public void AuthenticatedSteamReplacementForZeroSteamAnnouncement_WaitsThenMaps()
    {
        using var fixture = new Fixture(startNetwork: true, authenticatedSteamId: 9001);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, replacementCredential),
            expectConnected: true,
            afterConnected: () =>
            {
                fixture.MissionContext.Verify(
                    context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
                    Times.Once);
                fixture.Announce("direct-host", steamId: 0, replacementCredential);
            },
            expectedMapInvocations: 2);

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void ZeroSteamIdAnnouncementBeforeConnection_MapsMatchingCredential()
    {
        using var fixture = new Fixture();
        var credential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, credential);
        var peer = fixture.TrackPending("direct-host", credential, actualSteamId: 9001);

        fixture.Client.OnPeerConnected(peer);

        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", peer),
            Times.Once);
    }

    [Fact]
    public void ConnectionBeforeZeroSteamIdAnnouncement_WaitsThenMapsMatchingCredential()
    {
        using var fixture = new Fixture();
        var credential = Guid.NewGuid();
        var peer = fixture.TrackPending("direct-host", credential, actualSteamId: 9001);

        fixture.Client.OnPeerConnected(peer);
        fixture.MissionContext.Verify(
            context => context.MapPeer(It.IsAny<string>(), It.IsAny<NetPeer>()),
            Times.Never);

        fixture.Announce("direct-host", steamId: 0, credential);

        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", peer),
            Times.Once);
    }

    [Theory]
    [InlineData(DeliveryMethod.ReliableOrdered)]
    [InlineData(DeliveryMethod.ReliableUnordered)]
    [InlineData(DeliveryMethod.ReliableSequenced)]
    public void ReliablePayloadBeforeAnnouncement_IsDeliveredOnlyAfterMapping(DeliveryMethod method)
    {
        using var fixture = new Fixture(startNetwork: true);
        var credential = Guid.NewGuid();

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, credential),
            expectConnected: true,
            beforeMapping: remotePeer =>
            {
                remotePeer.Send(new byte[] { 1 }, method);
                fixture.WaitForBufferedPayloads(1);
                remotePeer.Send(new byte[] { 2 }, method);
                fixture.WaitForBufferedPayloads(2);
                fixture.Serializer.Verify(value => value.Deserialize(It.IsAny<byte[]>()), Times.Never);
                Assert.Empty(fixture.ReceivedPayloads);

                fixture.Announce("direct-host", steamId: 0, credential);
                remotePeer.Send(new byte[] { 3 }, method);
            },
            afterMapping: () =>
            {
                Assert.True(SpinWait.SpinUntil(
                    () => fixture.ReceivedPayloads.Count == 3,
                    TimeSpan.FromSeconds(5)), "Buffered reliable mission payloads were not delivered.");
                Assert.Equal(new[] { 1, 2, 3 }, fixture.ReceivedPayloads.ToArray());
                fixture.WaitForBufferedPayloads(0);
            });
    }

    [Theory]
    [InlineData("credential-mismatch")]
    [InlineData("steam-mismatch")]
    [InlineData("departure")]
    [InlineData("disconnect")]
    [InlineData("disconnect-then-credential-mismatch")]
    [InlineData("disconnect-then-steam-mismatch")]
    [InlineData("local-rotation")]
    [InlineData("instance-change")]
    [InlineData("mission-end")]
    public void PendingReliablePayloads_AreDiscardedWhenRouteIsInvalidated(string reason)
    {
        using var fixture = new Fixture(startNetwork: true);
        var credential = Guid.NewGuid();
        fixture.SetLocalCredential(Guid.NewGuid());

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, credential),
            expectConnected: true,
            expectedMapInvocations: 0,
            beforeMapping: remotePeer =>
            {
                remotePeer.Send(new byte[] { 1 }, DeliveryMethod.ReliableOrdered);
                fixture.WaitForBufferedPayloads(1);
                switch (reason)
                {
                    case "credential-mismatch":
                        fixture.Announce("direct-host", steamId: 0, Guid.NewGuid());
                        break;
                    case "steam-mismatch":
                        fixture.Announce("direct-host", steamId: 9001, credential);
                        break;
                    case "departure":
                        fixture.Depart("direct-host");
                        break;
                    case "disconnect":
                        remotePeer.Disconnect();
                        break;
                    case "disconnect-then-credential-mismatch":
                    case "disconnect-then-steam-mismatch":
                        remotePeer.Send(new byte[] { 2 }, DeliveryMethod.ReliableOrdered);
                        fixture.WaitForBufferedPayloads(2);
                        remotePeer.Disconnect();
                        Assert.True(SpinWait.SpinUntil(() => fixture.MissionContext.Invocations.Any(
                            call => call.Method.Name == nameof(IMissionContext.RemovePeer)), TimeSpan.FromSeconds(5)));
                        fixture.WaitForBufferedPayloads(2);
                        if (reason == "disconnect-then-credential-mismatch")
                            fixture.Announce("direct-host", steamId: 0, Guid.NewGuid());
                        else
                            fixture.Announce("direct-host", steamId: 9001, credential);
                        break;
                    case "local-rotation":
                        fixture.IssueLocalCredential(Guid.NewGuid());
                        break;
                    case "instance-change":
                        fixture.Client.ConnectToInstance("another-instance");
                        break;
                    case "mission-end":
                        fixture.Client.DisconnectPeers();
                        break;
                }
                fixture.WaitForBufferedPayloads(0);
                fixture.MissionContext.Verify(context => context.MapPeer(It.IsAny<string>(), It.IsAny<NetPeer>()), Times.Never);
                fixture.Serializer.Verify(value => value.Deserialize(It.IsAny<byte[]>()), Times.Never);
                Assert.Empty(fixture.ReceivedPayloads);
            });
    }

    [Fact]
    public void PendingReliablePayloadLimit_DisconnectsInsteadOfDroppingAcknowledgedState()
    {
        using var fixture = new Fixture(startNetwork: true);
        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, Guid.NewGuid()),
            expectConnected: true,
            expectedMapInvocations: 0,
            beforeMapping: remotePeer =>
            {
                for (int i = 0; i < 4096; i++)
                    remotePeer.Send(new byte[] { 1 }, DeliveryMethod.ReliableOrdered);
                fixture.WaitForBufferedPayloads(4096);
                remotePeer.Send(new byte[] { 2 }, DeliveryMethod.ReliableOrdered);
                fixture.WaitForBufferedPayloads(0);
                Assert.True(SpinWait.SpinUntil(
                    () => fixture.Client.ConnectedPeersCount == 0,
                    TimeSpan.FromSeconds(5)), "The overflowing unauthenticated route remained connected.");
                fixture.Serializer.Verify(value => value.Deserialize(It.IsAny<byte[]>()), Times.Never);
            });
    }

    [Theory]
    [InlineData("credential-rotation")]
    [InlineData("departure")]
    [InlineData("instance-change")]
    [InlineData("mission-end")]
    public void MappedBufferedPayload_InvalidatedDuringDeserializationIsNotPublished(string reason)
    {
        using var fixture = new Fixture(startNetwork: true);
        using var deserializing = new ManualResetEventSlim();
        using var allowDispatch = new ManualResetEventSlim();
        using var invalidating = new ManualResetEventSlim();
        using var deserialized = new ManualResetEventSlim();
        var credential = Guid.NewGuid();
        fixture.Serializer.Setup(value => value.Deserialize(It.IsAny<byte[]>()))
            .Returns<byte[]>(data =>
            {
                deserializing.Set();
                if (!allowDispatch.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("The test did not release buffered dispatch.");
                deserialized.Set();
                return new ReceivedMessage(data[0]);
            });

        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, credential),
            expectConnected: true,
            beforeMapping: remotePeer =>
            {
                remotePeer.Send(new byte[] { 1 }, DeliveryMethod.ReliableOrdered);
                fixture.WaitForBufferedPayloads(1);
                fixture.Announce("direct-host", steamId: 0, credential);
                Task? invalidation = null;
                try
                {
                    Assert.True(deserializing.Wait(TimeSpan.FromSeconds(5)));
                    invalidation = Task.Run(() =>
                    {
                        invalidating.Set();
                        switch (reason)
                        {
                            case "credential-rotation":
                                fixture.Announce("direct-host", steamId: 0, Guid.NewGuid());
                                break;
                            case "departure":
                                fixture.Depart("direct-host");
                                break;
                            case "instance-change":
                                fixture.Client.ConnectToInstance("another-instance");
                                break;
                            case "mission-end":
                                fixture.Client.DisconnectPeers();
                                break;
                        }
                    });
                    Assert.True(invalidating.Wait(TimeSpan.FromSeconds(5)));
                    Assert.True(invalidation.Wait(TimeSpan.FromSeconds(5)),
                        "Route invalidation blocked behind a receive handler.");
                }
                finally
                {
                    allowDispatch.Set();
                    if (invalidation != null)
                        Assert.True(invalidation.Wait(TimeSpan.FromSeconds(5)));
                }
                Assert.True(deserialized.Wait(TimeSpan.FromSeconds(5)));
                fixture.WaitForReceiveTick();
                Assert.Empty(fixture.ReceivedPayloads);
                fixture.WaitForBufferedPayloads(0);
            });
    }

    [Fact]
    public void LocalCredentialRotation_ClearsOldRouteBeforeAcceptingReplacementConnection()
    {
        using var fixture = new Fixture(startNetwork: true);
        var remoteCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, remoteCredential);
        var oldPeer = fixture.TrackPending("direct-host", remoteCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.IssueLocalCredential(Guid.NewGuid());

        fixture.IssueLocalCredential(Guid.NewGuid());

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.ConnectFromRemote(
            new ConnectionToken("direct-host", InstanceId, remoteCredential),
            expectConnected: true,
            expectedMapInvocations: 2);
        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void NatIntroductionWithRotatedCredential_WaitsForAnnouncementThenReplacesOldRoute()
    {
        using var fixture = new Fixture(startNetwork: true);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.SetLocalCredential(Guid.NewGuid());

        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65529),
            NatAddressType.Internal,
            new ConnectionToken("direct-host", InstanceId, oldCredential));
        Assert.Empty(fixture.PendingPeers);

        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65530),
            NatAddressType.Internal,
            new ConnectionToken("direct-host", InstanceId, replacementCredential));
        Assert.Empty(fixture.PendingPeers);

        fixture.Announce("direct-host", steamId: 0, replacementCredential);

        var replacementPeer = Assert.Single(
            fixture.PendingPeers,
            pair => pair.Value == "direct-host").Key;
        Assert.Equal(replacementCredential, fixture.GetPeerCredential(replacementPeer));
        fixture.Client.OnPeerConnected(replacementPeer);

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        Assert.Equal("direct-host", fixture.MappedPeers[replacementPeer]);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void NatIntroductionAfterOldRouteDisconnect_WaitsForRotatedAnnouncement()
    {
        using var fixture = new Fixture(startNetwork: true);
        var oldCredential = Guid.NewGuid();
        var replacementCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.SetLocalCredential(Guid.NewGuid());
        fixture.Client.OnPeerDisconnected(oldPeer, default);

        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65530),
            NatAddressType.Internal,
            new ConnectionToken("direct-host", InstanceId, replacementCredential));
        Assert.Empty(fixture.PendingPeers);

        fixture.Announce("direct-host", steamId: 0, replacementCredential);

        var replacementPeer = Assert.Single(
            fixture.PendingPeers,
            pair => pair.Value == "direct-host").Key;
        fixture.Client.OnPeerConnected(replacementPeer);

        Assert.Equal("direct-host", fixture.MappedPeers[replacementPeer]);
        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void DelayedOldNatIntroductionAfterRotatedAnnouncement_DoesNotBlockCurrentRoute()
    {
        using var fixture = new Fixture(startNetwork: true);
        var oldCredential = Guid.NewGuid();
        var currentCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.SetLocalCredential(Guid.NewGuid());

        fixture.Announce("direct-host", steamId: 0, currentCredential);
        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65529),
            NatAddressType.Internal,
            new ConnectionToken("direct-host", InstanceId, oldCredential));

        Assert.Empty(fixture.PendingPeers);

        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65530),
            NatAddressType.Internal,
            new ConnectionToken("direct-host", InstanceId, currentCredential));

        var currentPeer = Assert.Single(
            fixture.PendingPeers,
            pair => pair.Value == "direct-host").Key;
        Assert.Equal(currentCredential, fixture.GetPeerCredential(currentPeer));
        fixture.Client.OnPeerConnected(currentPeer);

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        Assert.Equal("direct-host", fixture.MappedPeers[currentPeer]);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("direct-host", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void DeferredNatIntroductionForSteamPeer_UsesAuthenticatedSteamRouteAfterAnnouncement()
    {
        using var fixture = new Fixture(startNetwork: true);
        var oldCredential = Guid.NewGuid();
        var currentCredential = Guid.NewGuid();
        var steamEndPoint = new IPEndPoint(IPAddress.Loopback, 65530);
        fixture.SteamBridge
            .Setup(bridge => bridge.TryConnect(9001, out steamEndPoint))
            .Returns(true);
        fixture.Announce("steam-peer", steamId: 9001, oldCredential);
        var oldPeer = fixture.TrackPending("steam-peer", oldCredential, actualSteamId: 9001);
        fixture.Client.OnPeerConnected(oldPeer);
        fixture.SetLocalCredential(Guid.NewGuid());

        fixture.Client.OnNatIntroductionSuccess(
            new IPEndPoint(IPAddress.Loopback, 65529),
            NatAddressType.Internal,
            new ConnectionToken("steam-peer", InstanceId, currentCredential));
        fixture.Announce("steam-peer", steamId: 9001, currentCredential);

        var currentPeer = Assert.Single(
            fixture.PendingPeers,
            pair => pair.Value == "steam-peer").Key;
        Assert.Equal(currentCredential, fixture.GetPeerCredential(currentPeer));
        fixture.Client.OnPeerConnected(currentPeer);

        Assert.Equal("steam-peer", fixture.MappedPeers[currentPeer]);
        fixture.SteamBridge.Verify(
            bridge => bridge.TryConnect(9001, out steamEndPoint),
            Times.Once);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("steam-peer", It.IsAny<NetPeer>()),
            Times.Exactly(2));
    }

    [Fact]
    public void DepartureDuringCredentialRotation_RemovesEveryTrackedRoute()
    {
        using var fixture = new Fixture();
        var oldCredential = Guid.NewGuid();
        fixture.Announce("direct-host", steamId: 0, oldCredential);
        var oldPeer = fixture.TrackPending("direct-host", oldCredential, actualSteamId: 0);
        fixture.Client.OnPeerConnected(oldPeer);
        var replacementPeer = fixture.TrackPending(
            "direct-host",
            Guid.NewGuid(),
            actualSteamId: 0);

        fixture.Depart("direct-host");

        Assert.DoesNotContain(oldPeer, fixture.MappedPeers.Keys);
        Assert.DoesNotContain(replacementPeer, fixture.PendingPeers.Keys);
        fixture.MissionContext.Verify(context => context.RemovePeer(oldPeer), Times.Once);
    }

    [Fact]
    public void MultipleZeroSteamIdControllers_MapOnlyTheirDistinctCredentials()
    {
        using var fixture = new Fixture();
        var firstCredential = Guid.NewGuid();
        var secondCredential = Guid.NewGuid();
        var firstPeer = fixture.TrackPending("first", firstCredential, actualSteamId: 9001);
        var secondPeer = fixture.TrackPending("second", secondCredential, actualSteamId: 9002);
        fixture.Client.OnPeerConnected(firstPeer);
        fixture.Client.OnPeerConnected(secondPeer);

        fixture.Announce("second", steamId: 0, secondCredential);
        fixture.Announce("first", steamId: 0, firstCredential);

        fixture.MissionContext.Verify(context => context.MapPeer("first", firstPeer), Times.Once);
        fixture.MissionContext.Verify(context => context.MapPeer("second", secondPeer), Times.Once);
        fixture.MissionContext.Verify(
            context => context.MapPeer("first", secondPeer),
            Times.Never);
        fixture.MissionContext.Verify(
            context => context.MapPeer("second", firstPeer),
            Times.Never);
    }

    [Fact]
    public void CredentialMismatch_RemovesPendingPeerWithoutMapping()
    {
        using var fixture = new Fixture();
        var peer = fixture.TrackPending("direct-host", Guid.NewGuid(), actualSteamId: 9001);
        fixture.Client.OnPeerConnected(peer);

        fixture.Announce("direct-host", steamId: 0, Guid.NewGuid());

        fixture.MissionContext.Verify(
            context => context.MapPeer(It.IsAny<string>(), It.IsAny<NetPeer>()),
            Times.Never);
        Assert.False(fixture.PendingPeers.ContainsKey(peer));
    }

    private sealed class NatIntroductionFixture : INatPunchListener, IDisposable
    {
        private readonly NetManager netManager = new(null) { NatPunchEnabled = true };

        public MissionManager Manager { get; }
        public NetPeer FirstPeer { get; }
        public NetPeer SecondPeer { get; }
        public List<string> ReceivedTokens { get; } = new();
        public IPEndPoint Endpoint => new(IPAddress.Loopback, netManager.LocalPort);

        /// <summary>Starts a loopback rendezvous socket with two fake campaign peers.</summary>
        public NatIntroductionFixture()
        {
            FirstPeer = CreateCampaignPeer(1);
            SecondPeer = CreateCampaignPeer(2);
            var players = new Mock<IPlayerManager>();
            var firstPeer = FirstPeer;
            var secondPeer = SecondPeer;
            players.Setup(manager => manager.TryGetPeer("first", out firstPeer)).Returns(true);
            players.Setup(manager => manager.TryGetPeer("second", out secondPeer)).Returns(true);
            Manager = new MissionManager(players.Object);
            netManager.NatPunchModule.Init(this);
            Assert.True(netManager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
        }

        public string Authorize(Fixture fixture, NetPeer campaignPeer, string controllerId)
        {
            var request = fixture.IntroductionRequests.Last();
            Assert.True(Manager.TryAuthorizeIntroduction(
                campaignPeer, controllerId, request.InstanceId, request.RequestId, out var token));
            fixture.AuthorizeIntroduction(request, token);
            return token;
        }

        public void PollUntil(Func<bool> completed, params Fixture[] clients)
        {
            var timeout = Stopwatch.StartNew();
            while (timeout.Elapsed < TimeSpan.FromSeconds(5) && !completed())
            {
                netManager.PollEvents();
                netManager.NatPunchModule.PollEvents();
                foreach (var client in clients) client.Client.Update(TimeSpan.Zero);
                Thread.Sleep(2);
            }
            Assert.True(completed(), "The loopback NAT handshake did not reach its expected state.");
        }

        public void OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
        {
            ReceivedTokens.Add(token);
            Manager.HandleIntroductionRequest(netManager.NatPunchModule, localEndPoint, remoteEndPoint, token);
        }

        public void OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token) { }

        public void Dispose() => netManager.Stop();

        private NetPeer CreateCampaignPeer(int id) => (NetPeer)PeerConstructor.Invoke(new object[]
        {
            netManager,
            new IPEndPoint(IPAddress.Loopback, 54000 + id),
            id,
        });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TestMessageBroker messageBroker = new();
        private readonly MissionContext membershipContext;
        private readonly NetManager netManager;
        private int nextPeerId;

        public Mock<IMissionContext> MissionContext { get; } = new();
        public Mock<ISteamMissionBridge> SteamBridge { get; } = new();
        public Mock<IRelayNetwork> RelayNetwork { get; } = new();
        public List<NetworkRequestMissionIntroduction> IntroductionRequests { get; } = new();
        public Mock<ICommonSerializer> Serializer { get; } = new();
        public ConcurrentQueue<int> ReceivedPayloads { get; } = new();
        public LiteNetP2PClient Client { get; }
        public Dictionary<NetPeer, string> PendingPeers { get; }
        public Dictionary<NetPeer, string> MappedPeers { get; }

        /// <summary>Builds a mission client whose socket, when started, binds loopback only.</summary>
        public Fixture(bool startNetwork = false, ulong authenticatedSteamId = 0,
            string controllerId = "local", bool isTunneled = true, IPEndPoint? rendezvousEndpoint = null)
        {
            var config = new Mock<INetworkConfig>();
            config.SetupGet(value => value.DisconnectTimeout).Returns(TimeSpan.FromSeconds(5));
            config.SetupGet(value => value.PingInterval).Returns(TimeSpan.FromSeconds(1));
            config.SetupGet(value => value.ReconnectDelay).Returns(TimeSpan.FromMilliseconds(500));
            config.SetupGet(value => value.IsTunneled).Returns(isTunneled);
            config.SetupGet(value => value.BindAddressIPv4).Returns(IPAddress.Loopback);
            config.SetupGet(value => value.BindAddressIPv6).Returns(IPAddress.IPv6Loopback);
            RelayNetwork.SetupGet(network => network.ServerEndpoint).Returns(rendezvousEndpoint!);
            RelayNetwork.Setup(network => network.SendAll(It.IsAny<IMessage>()))
                .Callback<IMessage>(message =>
                {
                    if (message is NetworkRequestMissionIntroduction request)
                        IntroductionRequests.Add(request);
                });
            var controllerIdProvider = new Mock<IControllerIdProvider>();
            controllerIdProvider.SetupGet(provider => provider.ControllerId).Returns(controllerId);
            membershipContext = new MissionContext(messageBroker, controllerIdProvider.Object);
            MissionContext.SetupGet(context => context.ControllersInMission)
                .Returns(() => membershipContext.ControllersInMission);
            if (authenticatedSteamId != 0)
            {
                ulong resolvedSteamId = authenticatedSteamId;
                SteamBridge
                    .Setup(bridge => bridge.TryGetRemoteSteamId(
                        It.IsAny<IPEndPoint>(),
                        out resolvedSteamId))
                    .Returns(true);
            }

            Serializer.Setup(value => value.Deserialize(It.IsAny<byte[]>()))
                .Returns<byte[]>(data => new ReceivedMessage(data[0]));
            var messageHandler = new Mock<IMessagePacketHandler>();
            messageHandler.Setup(value => value.PublishEvent(It.IsAny<NetPeer>(), It.IsAny<IMessage>()))
                .Callback<NetPeer, IMessage>((peer, message) =>
                {
                    ReceivedPayloads.Enqueue(((ReceivedMessage)message).Value);
                });

            Client = new LiteNetP2PClient(
                config.Object,
                RelayNetwork.Object,
                MissionContext.Object,
                Serializer.Object,
                messageBroker,
                new Mock<IPacketManager>().Object,
                messageHandler.Object,
                controllerIdProvider.Object,
                SteamBridge.Object,
                new Mock<IMovementPacketCompressor>().Object,
                new ReliableMessageBatcher<string>(Serializer.Object),
                () => new Common.Logging.ReceivePathDiagnostics());
            Client.ConnectToInstance(InstanceId);
            if (startNetwork) Client.Start();

            netManager = (NetManager)typeof(LiteNetP2PClient)
                .GetField("netManager", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(Client)!;
            PendingPeers = GetDictionary<NetPeer, string>("pendingPeerControllers");
            MappedPeers = GetDictionary<NetPeer, string>("mappedPeerControllers");
        }

        public Guid IntroductionRequestId =>
            (Guid)typeof(LiteNetP2PClient)
                .GetField("introductionRequestId", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(Client)!;

        /// <summary>Starts the client's socket on loopback without its poller, so the test drives polling.</summary>
        public void StartForManualPolling() => Assert.True(netManager.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));

        public void AuthorizeIntroduction(NetworkRequestMissionIntroduction request, string token)
        {
            messageBroker.Publish(this,
                new NetworkMissionIntroductionAuthorized(request.InstanceId, request.RequestId, token));
        }

        public NetPeer TrackPending(string controllerId, Guid credential, ulong actualSteamId)
        {
            var peer = (NetPeer)PeerConstructor.Invoke(new object[]
            {
                netManager,
                new IPEndPoint(IPAddress.Loopback, 55000 + ++nextPeerId),
                nextPeerId,
            });
            PendingPeers[peer] = controllerId;
            GetDictionary<NetPeer, Guid>("peerCredentials")[peer] = credential;
            GetDictionary<NetPeer, ulong>("peerSteamIds")[peer] = actualSteamId;
            return peer;
        }

        public void Announce(string controllerId, ulong steamId, Guid credential)
        {
            messageBroker.Publish(
                this,
                new NetworkMissionPeerEntered(controllerId, InstanceId, steamId, credential));
        }

        public void Depart(string controllerId)
        {
            messageBroker.Publish(this, new MissionPeerLeft(controllerId, InstanceId));
        }

        public void IssueLocalCredential(Guid credential)
        {
            messageBroker.Publish(
                this,
                new NetworkMissionCredentialIssued(InstanceId, credential));
        }

        public Guid GetPeerCredential(NetPeer peer) =>
            GetDictionary<NetPeer, Guid>("peerCredentials")[peer];

        public void SetLocalCredential(Guid credential)
        {
            typeof(LiteNetP2PClient)
                .GetField("localPeerCredential", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(Client, credential);
        }

        /// <summary>Connects a separate loopback peer with <paramref name="token"/> and waits for the expected outcome.</summary>
        public void ConnectFromRemote(
            ConnectionToken token,
            bool expectConnected,
            Action? afterConnected = null,
            int expectedMapInvocations = 1,
            Action<NetPeer>? beforeMapping = null,
            Action? afterMapping = null)
        {
            var listener = new EventBasedNetListener();
            bool connected = false;
            bool disconnected = false;
            listener.PeerConnectedEvent += _ => connected = true;
            listener.PeerDisconnectedEvent += (_, _) => disconnected = true;
            var remote = new NetManager(listener);
            try
            {
                Assert.True(remote.Start(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));
                var remotePeer = remote.Connect(
                    new IPEndPoint(IPAddress.Loopback, netManager.LocalPort),
                    (string)token);

                var timeout = Stopwatch.StartNew();
                while (timeout.Elapsed < TimeSpan.FromSeconds(5) &&
                    !(expectConnected ? connected : disconnected))
                {
                    remote.PollEvents();
                    Thread.Sleep(5);
                }

                if (expectConnected)
                {
                    Assert.True(connected, "The matching connection request was not accepted.");
                    beforeMapping?.Invoke(remotePeer);
                    afterConnected?.Invoke();
                    Assert.True(
                        SpinWait.SpinUntil(
                            () => MissionContext.Invocations.Count(invocation =>
                                invocation.Method.Name == nameof(IMissionContext.MapPeer) &&
                                Equals(invocation.Arguments[0], token.ControllerId)) >=
                                expectedMapInvocations,
                            TimeSpan.FromSeconds(5)),
                        "The accepted connection was not mapped to its controller.");
                    afterMapping?.Invoke();
                }
                else
                    Assert.True(disconnected, "The invalid connection request was not rejected.");
            }
            finally
            {
                remote.Stop();
            }
        }

        public void Dispose()
        {
            Client.Dispose();
            membershipContext.Dispose();
        }

        public void WaitForBufferedPayloads(int expected)
        {
            var gate = typeof(LiteNetP2PClient)
                .GetField("peerGate", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(Client)!;
            var count = typeof(LiteNetP2PClient)
                .GetField("pendingReliablePayloadCount", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                lock (gate) return (int)count.GetValue(Client)! == expected;
            }, TimeSpan.FromSeconds(5)), $"Expected {expected} buffered reliable payloads.");
        }

        public void WaitForReceiveTick()
        {
            // Stop only the poller; another route cleanup here would mask a missing generation check.
            var poller = (Common.Util.Poller)typeof(LiteNetP2PClient)
                .GetField("poller", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(Client)!;
            Assert.True(poller.StopAndWait(TimeSpan.FromSeconds(5)),
                "The receive poller did not finish its tick.");
        }

        private Dictionary<TKey, TValue> GetDictionary<TKey, TValue>(string fieldName)
            where TKey : notnull
        {
            return (Dictionary<TKey, TValue>)typeof(LiteNetP2PClient)
                .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(Client)!;
        }
    }

    private sealed record ReceivedMessage(int Value) : IMessage;
}
