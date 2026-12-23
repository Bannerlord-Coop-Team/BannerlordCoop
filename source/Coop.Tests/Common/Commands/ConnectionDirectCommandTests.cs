#if DEBUG
using Common;
using Common.Commands;
using Coop.Api.Commands;
using Common.Network;
using Common.PacketHandlers;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Client;
using Coop.Core.Client.Messages;
using Coop.Core.Client.Services.Session;
using Coop.Core.Common.Commands;
using GameInterface;
using LiteNetLib;
using Moq;
using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Commands;

[Collection(ModInformationRoleCollection.Name)]
public class ConnectionDirectCommandTests
{
    private const int PollMs = 15;
    private const int DisconnectTimeoutMs = 15_000;

    [Fact]
    public void SessionCommands_AreDirectCommandsInTheOwningType()
    {
        Type[] commandTypes = typeof(JoinDebugCommands).GetNestedTypes(BindingFlags.Public)
            .Where(type => typeof(ICoopCommand).IsAssignableFrom(type))
            .ToArray();

        Assert.Equal(7, commandTypes.Length);
        Assert.All(commandTypes, type =>
        {
            Assert.Equal(typeof(object), type.BaseType);
            Assert.Equal(new[] { typeof(ICoopCommand) }, type.GetInterfaces());
            Assert.EndsWith("CoopCommand", type.Name);
        });
    }

    [Fact]
    public void Reconnect_RemainsAProcessLifetimeAttributedCommand()
    {
        MethodInfo method = typeof(JoinDebugCommands).GetMethod(
            nameof(JoinDebugCommands.Reconnect),
            BindingFlags.Public | BindingFlags.Static);

        Assert.NotNull(method);
        Assert.True(method.IsDefined(
            typeof(CommandLineFunctionality.CommandLineArgumentFunction),
            inherit: false));
    }

    [Fact]
    public void ReconnectWithoutSession_RestartsThroughProcessLifetimeStarter()
    {
        bool wasServer = ModInformation.IsServer;
        bool started = false;
        try
        {
            ModInformation.IsServer = false;
            ContainerProvider.Clear();
            JoinDebugCommands.ConfigureClientSessionStarter(() =>
            {
                started = true;
                return true;
            });

            string output = JoinDebugCommands.Reconnect(new System.Collections.Generic.List<string>());

            Assert.True(started);
            Assert.Equal("Client co-op session restarted after teardown.", output);
        }
        finally
        {
            JoinDebugCommands.ResetClientSessionStarter();
            ModInformation.IsServer = wasServer;
        }
    }

    [Fact]
    public void DropTransport_ClosesServerPeerWithoutPublishingLocalDisconnect()
    {
        const string token = "drop-transport-test";
        var listener = new EventBasedNetListener();
        listener.ConnectionRequestEvent += request => request.AcceptIfKey(token);
        DisconnectReason? remoteReason = null;
        listener.PeerDisconnectedEvent += (_, info) => remoteReason = info.Reason;

        var server = new NetManager(listener)
        {
            // A timeout cannot satisfy the assertion; the server must receive a transport close.
            DisconnectTimeout = DisconnectTimeoutMs,
        };
        try
        {
            Assert.True(server.StartInManualMode(IPAddress.Loopback, IPAddress.IPv6Loopback, 0));

            var config = new Mock<INetworkConfig>();
            config.SetupGet(value => value.Address).Returns(IPAddress.Loopback.ToString());
            config.SetupGet(value => value.Port).Returns(server.LocalPort);
            config.SetupGet(value => value.Token).Returns(token);
            config.SetupGet(value => value.BindAddressIPv4).Returns(IPAddress.Loopback);
            config.SetupGet(value => value.BindAddressIPv6).Returns(IPAddress.IPv6Loopback);
            config.SetupGet(value => value.DisconnectTimeout).Returns(TimeSpan.FromMilliseconds(DisconnectTimeoutMs));
            config.SetupGet(value => value.UpdateTime).Returns(TimeSpan.FromMilliseconds(PollMs));
            config.SetupGet(value => value.NetworkPollInterval).Returns(TimeSpan.FromMilliseconds(PollMs));

            using var cancellation = new CancellationTokenSource();
            using var broker = new TestMessageBroker();
            using var client = new CoopClient(config.Object, broker, Mock.Of<IPacketManager>(),
                Mock.Of<IMessagePacketHandler>(), Mock.Of<ICommonSerializer>(),
                Mock.Of<IReliableMessageBatcher<NetPeer>>(), cancellation, Mock.Of<IRentedServerLocator>());
            client.Start();
            PumpUntil(server, () => broker.GetMessagesFromType<NetworkConnected>().Any());

            var command = new JoinDebugCommands.DropTransportCoopCommand(client);
            var result = command.ProcessCommand(new CoopCommandArgsFactory().FromValues(Array.Empty<string>()));

            Assert.True(result.Succeeded, result.Output);
            PumpUntil(server, () => remoteReason.HasValue);
            Assert.Equal(DisconnectReason.RemoteConnectionClose, remoteReason);

            // A queued local disconnect would be delivered on a subsequent client poll.
            var observation = Stopwatch.StartNew();
            PumpUntil(server, () => observation.ElapsedMilliseconds >= 7 * PollMs);
            Assert.Empty(broker.GetMessagesFromType<NetworkDisconnected>());
        }
        finally
        {
            server.Stop();
        }
    }

    private static void PumpUntil(NetManager server, Func<bool> complete)
    {
        var timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            server.PollEvents();
            server.ManualUpdate(PollMs);
            Thread.Sleep(1);
        }

        Assert.True(complete(), "The loopback transport did not reach the expected state.");
    }

    [Fact]
    public void DisconnectServerRejection_IsExplicitFailure()
    {
        bool wasServer = ModInformation.IsServer;
        try
        {
            ModInformation.IsServer = true;
            var command = new JoinDebugCommands.DisconnectCoopCommand();

            CoopCommandResult result = command.ProcessCommand(
                new CoopCommandArgsFactory().FromValues(Array.Empty<string>()));

            Assert.False(result.Succeeded);
            Assert.Equal("command_failed", result.ErrorCode);
        }
        finally
        {
            ModInformation.IsServer = wasServer;
        }
    }
}
#endif
