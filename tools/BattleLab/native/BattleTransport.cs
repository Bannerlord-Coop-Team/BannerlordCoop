using LiteNetLib;
using LiteNetLib.Utils;
using System.Net;

namespace BattleLab;

/// <summary>Outgoing traffic controls in milliseconds for delay and mission seconds for cutoff.</summary>
internal sealed record NetworkConditions(int ReliableDelayMs = 0, float StopUnreliableAt = 0);

/// <summary>A star. The listener forwards opaque payloads without applying the sender's delay twice.</summary>
internal sealed class BattleTransport : IDisposable
{
    private enum Frame : byte { Join, Start, Data, Done, Release }

    private readonly NetManager manager;
    private readonly string[] participants;
    private NetworkConditions conditions = new();
    private float? firstMovement;

    private readonly string runId;
    private readonly bool host;
    private readonly Dictionary<string, NetPeer> links = new();
    private readonly HashSet<NetPeer> finished = new();
    private readonly Queue<(float Due, string Target, byte[] Payload)> delayed = new();
    private NetPeer listener;
    private bool done;
    private bool released;

    public bool Ready { get; private set; }
    public bool Complete => released && (!host || links.Count == 0);
    public IPEndPoint Relay => listener;
    public event Action<string, NetPeer> Joined;
    public event Action<NetPeer, byte[]> Received;

    public BattleTransport(string[] participants, string role, string runId)
    {
        this.participants = participants;
        this.runId = runId;
        host = role == participants[0];
        var events = new EventBasedNetListener();
        manager = new NetManager(events) { AutoRecycle = true, IPv6Enabled = false, MaxConnectAttempts = 80 };
        events.ConnectionRequestEvent += request =>
        {
            if (host && !Ready) request.AcceptIfKey(runId);
            else request.Reject();
        };
        events.PeerConnectedEvent += peer =>
        {
            if (host) return;
            listener = peer;
            peer.Send(Encode(Frame.Join, role), DeliveryMethod.ReliableOrdered);
        };
        events.NetworkReceiveEvent += (peer, reader, _, method) =>
            Receive(peer, reader, method);
        events.PeerDisconnectedEvent += (peer, info) =>
        {
            if (!released) throw new IOException($"Participant disconnected before completion ({info.Reason})");
            if (host && peer.Tag is string roleId) links.Remove(roleId);
        };
    }

    public void Configure(NetworkConditions settings)
    {
        conditions = settings;
        firstMovement = null;
    }

    public void Start(string address, int port)
    {
        bool local = string.IsNullOrWhiteSpace(address);
        if (!manager.Start(local ? IPAddress.Loopback : IPAddress.Any, IPAddress.IPv6Loopback, host ? port : 0))
            throw new IOException("Cannot bind battle transport");
        if (!host && manager.Connect(local ? IPAddress.Loopback.ToString() : address, port, runId) == null)
            throw new IOException("Cannot connect to battle host");
    }

    private static byte[] Encode(Frame frame, string address = null, byte[] payload = null)
    {
        var writer = new NetDataWriter();
        writer.Put((byte)frame);
        if (address != null) writer.Put(address);
        if (payload != null) writer.Put(payload);
        return writer.CopyData();
    }

    private void Receive(NetPeer peer, NetPacketReader reader, DeliveryMethod method)
    {
        var frame = (Frame)reader.GetByte();
        switch (frame)
        {
            case Frame.Join when host && !Ready:
                string role = reader.GetString();
                if (peer.Tag != null || !participants.Skip(1).Contains(role) || !links.TryAdd(role, peer))
                    throw new InvalidDataException($"Unexpected participant {role}");
                peer.Tag = role;
                Joined?.Invoke(role, peer);
                if (links.Count == participants.Length - 1)
                {
                    Ready = true;
                    manager.SendToAll(Encode(Frame.Start), DeliveryMethod.ReliableOrdered);
                }
                break;
            case Frame.Start when !host:
                Ready = true;
                break;
            case Frame.Data:
                string target = reader.GetString();
                var payload = reader.GetRemainingBytes();
                if (!host || target == "" || target == participants[0])
                    Received(peer, payload);
                if (host && target != participants[0])
                    Forward(target, payload, method, peer);
                break;
            case Frame.Done when host:
                finished.Add(peer);
                break;
            case Frame.Release when !host && done:
                released = true;
                break;
            default:
                throw new InvalidDataException($"Unexpected transport frame {frame}");
        }
    }

    public void Send(string target, byte[] payload, DeliveryMethod method, float now)
    {
        if (done) throw new InvalidOperationException("Cannot send after the mission deadline");
        if (method == DeliveryMethod.Unreliable && conditions.StopUnreliableAt > 0)
        {
            firstMovement ??= now;
            if (now - firstMovement >= conditions.StopUnreliableAt) return;
        }
        // A new delay never lets a later reliable payload overtake a queued one.
        if (method == DeliveryMethod.ReliableOrdered && (conditions.ReliableDelayMs > 0 || delayed.Count > 0))
            delayed.Enqueue((now + conditions.ReliableDelayMs / 1000f, target, payload));
        else
            Forward(target, payload, method);
    }

    private void Forward(string target, byte[] payload, DeliveryMethod method, NetPeer except = null)
    {
        var bytes = Encode(Frame.Data, target, payload);
        if (!host)
            listener.Send(bytes, method);
        else if (target != "")
            links[target].Send(bytes, method);
        else
            foreach (var link in links.Values)
                if (link != except) link.Send(bytes, method);
    }

    public void Poll(float now)
    {
        manager.PollEvents();
        while (delayed.TryPeek(out var item) && item.Due <= now)
        {
            delayed.Dequeue();
            Forward(item.Target, item.Payload, DeliveryMethod.ReliableOrdered);
        }
        if (host && done && !released && finished.Count == participants.Length - 1)
        {
            released = true;
            manager.SendToAll(Encode(Frame.Release), DeliveryMethod.ReliableOrdered);
        }
    }

    // Stop new local traffic but keep forwarding until every sender has finished.
    public void Finish()
    {
        if (delayed.Count != 0) throw new InvalidOperationException("Undelivered traffic at mission end");
        done = true;
        listener?.Send(Encode(Frame.Done), DeliveryMethod.ReliableOrdered);
    }

    public void Dispose() => manager.Stop();
}
