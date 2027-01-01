using Common;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Coalescing;
using Common.PacketHandlers;
using Coop.Core.Server.Services.MobileParties.Messages;
using Coop.Core.Server.Services.MobileParties.Packets;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Messages.Behavior;
using LiteNetLib;

namespace Coop.Core.Server.Services.MobileParties.PacketHandlers;

/// <summary>
/// Handles incoming <see cref="RequestMobilePartyBehaviorPacket"/>
/// </summary>
internal class RequestMobilePartyBehaviorPacketHandler : IPacketHandler
{
    // Coalescer channel for per-party behavior updates; only the latest behavior per party is sent each tick.
    private const string PartyBehaviorUpdateChannel = "PartyBehaviorUpdate";

    public PacketType PacketType => PacketType.RequestUpdatePartyBehavior;

    private readonly IPacketManager packetManager;
    private readonly ISendCoalescer coalescer;
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IPartyBehaviorWireMapper wireMapper;
    private readonly IPartyBehaviorSendTracker sendTracker;

    public RequestMobilePartyBehaviorPacketHandler(
        IPacketManager packetManager,
        ISendCoalescer coalescer,
        IMessageBroker messageBroker,
        INetwork network,
        IPartyBehaviorWireMapper wireMapper,
        IPartyBehaviorSendTracker sendTracker)
    {
        this.packetManager = packetManager;
        this.coalescer = coalescer;
        this.messageBroker = messageBroker;
        this.network = network;
        this.wireMapper = wireMapper;
        this.sendTracker = sendTracker;
        packetManager.RegisterPacketHandler(this);

        messageBroker.Subscribe<PartyBehaviorUpdated>(Handle_PartyBehaviorUpdated);
    }

    public void Dispose()
    {
        packetManager.RemovePacketHandler(this);

        messageBroker.Unsubscribe<PartyBehaviorUpdated>(Handle_PartyBehaviorUpdated);
    }

    public void HandlePacket(NetPeer peer, IPacket packet)
    {
        RequestMobilePartyBehaviorPacket convertedPacket = (RequestMobilePartyBehaviorPacket)packet;

        GameThread.RunSafe(() =>
        {
            // The owner already applied this order, so the server's reply must not be skipped as a repeat.
            sendTracker.Forget(convertedPacket.BehaviorUpdateData.MobilePartyId);

            if (!wireMapper.TryFromNetwork(convertedPacket.BehaviorUpdateData, out var data)) return;

            messageBroker.Publish(this, new UpdatePartyBehavior(ref data, alreadyOnGameThread: true));
        }, context: nameof(RequestMobilePartyBehaviorPacketHandler));
    }

    private void Handle_PartyBehaviorUpdated(MessagePayload<PartyBehaviorUpdated> payload)
    {
        var data = payload.What.BehaviorUpdateData;

        if (!wireMapper.TryToNetwork(data, out var networkData)) return;

        // Skip an order clients already have.
        if (!sendTracker.ShouldSend(networkData)) return;

        // Coalesce per party: repeated behavior changes to one party collapse into a single latest-wins send per tick.
        var key = new CoalesceKey(PartyBehaviorUpdateChannel, networkData.MobilePartyId);
        coalescer.Enqueue(key, new LatestWinsPayload(new NetworkUpdatePartyBehavior(networkData)));

        if (data.ForcePosition)
            coalescer.FlushInstance(key.InstanceId, network);
    }
}
