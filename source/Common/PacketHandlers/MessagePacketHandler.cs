using Common;
using Common.BattleBenchmark;
using Common.Logging;
using Common.Messaging;
using Coop.Api.Messaging;
using Common.Serialization;
using LiteNetLib;
using ProtoBuf;
using ProtoBuf.Meta;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Common.PacketHandlers;

public interface IMessagePacketHandler : IPacketHandler
{
    // Also invoked from OnNetworkReceive for a bare received message that arrived without a MessagePacket layer.
    void PublishEvent(NetPeer peer, IMessage message);
}

public class MessagePacketHandler : IMessagePacketHandler
{
    private readonly ILogger Logger = LogManager.GetLogger<MessagePacketHandler>();

    public PacketType PacketType => PacketType.Message;

    private readonly IMessageBroker messageBroker;
    private readonly IPacketManager packetManager;
    private readonly ICommonSerializer serializer;
    private readonly IBattleBenchmarkRecorder battleBenchmark;

    // The recorder is optional so the tests that build this handler directly don't need one.
    public MessagePacketHandler(
        IMessageBroker messageBroker,
        IPacketManager packetManager,
        ICommonSerializer serializer,
        IBattleBenchmarkRecorder battleBenchmark = null)
    {
        this.messageBroker = messageBroker;
        this.packetManager = packetManager;
        this.serializer = serializer;
        this.battleBenchmark = battleBenchmark;
        this.packetManager.RegisterPacketHandler(this);
    }

    public virtual void Dispose()
    {
        packetManager.RemovePacketHandler(this);
    }

    protected static readonly MethodInfo Publish = typeof(IMessageBroker).GetMethod(nameof(IMessageBroker.Publish));
    public virtual void HandlePacket(NetPeer peer, IPacket packet)
    {
        MessagePacket convertedPacket = (MessagePacket)packet;

        var networkEvent = serializer.Deserialize<IMessage>(convertedPacket.Data);

        PublishEvent(peer, networkEvent);
    }
    private readonly ConcurrentDictionary<Type, Action<IMessageBroker, NetPeer, IMessage>> publishFunctionCache = new();

    public virtual void PublishEvent(NetPeer peer, IMessage message)
    {
        if (message is null)
            throw new ArgumentNullException(nameof(message));

        var messageType = message.GetType();
        battleBenchmark?.RecordReceivedMessage(messageType);
        var publishInvoker = GetPublishInvoker(messageType);

        try
        {
            publishInvoker(messageBroker, peer, message);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            Logger.Error(ex.InnerException, "PublishEvent failed for {MessageType}", messageType);
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "PublishEvent failed for {MessageType}", messageType);
            throw;
        }
    }

    private Action<IMessageBroker, NetPeer, IMessage> GetPublishInvoker(Type messageType)
    {
        return publishFunctionCache.GetOrAdd(messageType, CreatePublishInvoker);
    }

    private Action<IMessageBroker, NetPeer, IMessage> CreatePublishInvoker(Type messageType)
    {
        var genericPublish = Publish.MakeGenericMethod(messageType);

        var brokerParam = Expression.Parameter(typeof(IMessageBroker), "broker");
        var peerParam = Expression.Parameter(typeof(NetPeer), "peer");
        var messageParam = Expression.Parameter(typeof(IMessage), "message");

        var call = Expression.Call(
            brokerParam,
            genericPublish,
            peerParam,
            Expression.Convert(messageParam, messageType));

        return Expression
            .Lambda<Action<IMessageBroker, NetPeer, IMessage>>(
                call,
                brokerParam,
                peerParam,
                messageParam)
            .Compile();
    }
}

[ProtoContract(SkipConstructor = true)]
public readonly struct MessagePacket : IPacket
{
    private const int MaxJoinCatchUpMergedBytes = 4096;
    public DeliveryMethod DeliveryMethod => DeliveryMethod.ReliableOrdered;

    public PacketType PacketType => PacketType.Message;

    [ProtoMember(1)]
    public readonly byte[] Data;

    /// <summary>
    /// The wrapped message's type, kept for send-side profiling. Not serialized, so it is null
    /// after the packet is deserialized on the receiving side — only set when sending.
    /// </summary>
    public readonly Type MessageType;

    // Send-side metadata only; the packet wire format is unchanged.
    public readonly string JoinCatchUpMergeKey;

    private MessagePacket(byte[] data, Type messageType, string joinCatchUpMergeKey)
    {
        Data = data;
        MessageType = messageType;
        JoinCatchUpMergeKey = joinCatchUpMergeKey;
    }

    public bool TryMergeForJoinCatchUp(
        MessagePacket next,
        ICommonSerializer serializer,
        out MessagePacket merged)
    {
        merged = default;
        if (string.IsNullOrEmpty(JoinCatchUpMergeKey) ||
            MessageType != next.MessageType ||
            JoinCatchUpMergeKey != next.JoinCatchUpMergeKey ||
            Data.Length > MaxJoinCatchUpMergedBytes || next.Data.Length > MaxJoinCatchUpMergedBytes)
            return false;

        // Read the frozen wire payload, never a caller-owned message or mutable operation array.
        if (serializer.Deserialize<IMessage>(Data) is not IJoinCatchUpMergeMessage previous ||
            !previous.TryMerge(serializer.Deserialize<IMessage>(next.Data), out var combined))
            return false;

        var candidate = Create(combined, serializer);
        // Bound receive work and never trade fewer queue entries for more retained bytes.
        if (candidate.Data.Length > MaxJoinCatchUpMergedBytes ||
            candidate.Data.Length > (long)Data.Length + next.Data.Length)
            return false;

        merged = candidate;
        return true;
    }

    /// <summary>
    /// Serializes <paramref name="message"/> and wraps it in a <see cref="MessagePacket"/>, capturing
    /// the message type alongside its bytes. This is the only way to build a message packet, so the
    /// serialized data and the type it was produced from can never diverge.
    /// </summary>
    public static MessagePacket Create(IMessage message, ICommonSerializer serializer)
    {
        if (RuntimeTypeModel.Default.IsDefined(message.GetType()) == false)
        {
            throw new ArgumentException($"Type {message.GetType().Name} is not serializable.");
        }

        return new MessagePacket(serializer.Serialize(message), message.GetType(),
            (message as IJoinCatchUpMergeMessage)?.JoinCatchUpMergeKey);
    }
}
