using Common.Messaging;
using Common.PacketHandlers;
using GameInterface.Services.MapEvents;
using Missions;
using Missions.Agents;
using Missions.Agents.Packets;
using Missions.Messages;
using TaleWorlds.MountAndBlade;

namespace BattleLab;

/// <summary>Observe delivery separately from the production handlers that accept or reject a sample.</summary>
internal sealed class BattleObservations : IDisposable
{
    private readonly CoopNetwork network;
    private readonly IMessageBroker broker;
    private readonly NetworkAgentRegistry registry;
    private readonly Dictionary<Guid, (int Count, long Sequence, float Time)> arrivals = new();

    public int MovementSamples { get; private set; }
    public long? LastSampleSequence { get; private set; }
    public float? LastMovement { get; private set; }
    public int RoutedDamage { get; private set; }
    public int ReceivedDamage { get; private set; }

    public string ReplaySource => BattleSpawnGate.RoutedBlowSourceControllerId;

    public BattleObservations(CoopNetwork network, IMessageBroker broker, NetworkAgentRegistry registry)
    {
        this.network = network;
        this.broker = broker;
        this.registry = registry;
        broker.Subscribe<NetworkApplyBattleDamage>(ObserveDamage);
        network.Sending += ObserveMessage;
        network.Receiving += ObservePacket;
    }

    private void ObservePacket(IPacket packet)
    {
        if (packet is not MovementPacket pose) return;
        MovementSamples++;
        LastMovement = network.Time;
        LastSampleSequence = pose.SampleSequence;
        // CapturePose sends the rider's GUID for a mounted movement sample.
        foreach (var id in pose.AgentGuids ?? Array.Empty<Guid>())
            arrivals[id] = (arrivals.GetValueOrDefault(id).Count + 1, pose.SampleSequence, network.Time);
    }

    public (string Owner, int Count, long? Sequence, float? Age) MovementFor(Agent actor)
    {
        if (!registry.TryGetAgentInfo(actor, out var info))
            return default;
        if (!arrivals.TryGetValue(info.AgentId, out var receipt))
            return (info.CurrentAuthority, 0, null, null);
        return (info.CurrentAuthority, receipt.Count, receipt.Sequence, network.Time - receipt.Time);
    }

    private void ObserveDamage(MessagePayload<NetworkApplyBattleDamage> payload)
    {
        ReceivedDamage++;
        Console.WriteLine($"Received damage from={payload.What.SourceControllerId} time={network.Time:F3}");
    }

    private void ObserveMessage(string destination, IMessage message)
    {
        if (message is not NetworkApplyBattleDamage hit) return;
        if (!registry.TryGetAgentInfo(hit.AttackerAgentId, out var attacker) ||
            !registry.TryGetAgentInfo(hit.VictimAgentId, out var victim))
            throw new InvalidDataException("Routed damage has an unknown attacker or victim");
        RoutedDamage++;
        string target = destination == "" ? "all" : destination;
        Console.WriteLine($"Route to={target} time={network.Time:F3} distance={attacker.Agent.Position.Distance(victim.Agent.Position):F3}");
    }

    public void Dispose()
    {
        broker.Unsubscribe<NetworkApplyBattleDamage>(ObserveDamage);
        network.Sending -= ObserveMessage;
        network.Receiving -= ObservePacket;
    }
}
