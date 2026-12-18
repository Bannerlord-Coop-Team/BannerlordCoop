using Common;
using Common.Logging;
using Common.Messaging;
using Common.Network;
using GameInterface.Registry.Auto;
using GameInterface.Services.Entity;
using GameInterface.Services.ItemObjects;
using GameInterface.Services.Locations;
using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Missions;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using Missions.Battles;
using Missions.Messages;
using Missions.Missiles.Handlers;
using Missions.Services.Network;
using Moq;
using ProtoBuf.Meta;
using Serilog.Events;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using AgentData = Missions.Agents.Packets.AgentData;

namespace BattleLab;

/// <summary>Compose the production receive pipeline for a single headless mission.</summary>
internal sealed class BattlePeer : IDisposable
{
    private readonly NetworkAgentRegistry registry;
    private readonly MissionContext context;
    private readonly CoopNetwork network;
    private readonly AgentMovementHandler movement;
    private readonly BattleDamageRouter damage;
    private string firstError;

    public BattleObservations Observed { get; }

    public BattlePeer(string role, string[] peers, BattleTransport transport)
    {
        OutputSinkManager.AddLogCallback(Console.WriteLine, LogEventLevel.Warning);
        OutputSinkManager.AddLogCallback(RecordError, LogEventLevel.Error);
        GameThread.Instance.MarkGameThread();
        ApplyPatches();
        var ids = new ControllerIdProvider();
        ids.SetControllerId(role);
        var hosts = new BattleHostRegistry(ids);
        hosts.Set("sandbox", new BattleHostAssignment(peers[0], peers.Skip(1).ToArray(), 1));
        var session = new BattleSession(ids, hosts);
        session.TryBegin("sandbox");
        BattleSpawnGate.BeginBattle("sandbox");

        var broker = MessageBroker.Instance;
        context = new MissionContext(broker, ids);
        foreach (string id in peers)
            broker.Publish(this, new NetworkMissionPeerEntered(id, session.InstanceId));
        // The listener sees direct connections. Other participants see one relay endpoint.
        if (transport != null) transport.Joined += context.MapPeer;
        var relay = new Mock<IRelayNetwork>();
        relay.SetupGet(n => n.ServerEndpoint).Returns(() => transport?.Relay);
        network = new CoopNetwork(transport, broker, context.ControllersInMission);
        registry = new NetworkAgentRegistry(ids);
        Observed = new BattleObservations(network, broker, registry);
        var repair = new PuppetMountStateRepairer();
        // Capture cadence is controlled by the experiment. Keep production receive and interpolation.
        movement = new AgentMovementHandler(network, network.Packets, broker, registry, ids,
            Mock.Of<IMovementBatchSender>(), repair, Mock.Of<IAgentVisualActionAccessor>(),
            Mock.Of<IMovementRateController>(), new MovementPriorityScheduler(), Mock.Of<IMovementDistanceBands>(),
            context, Mock.Of<INavalDeckMovementProbe>(), Mock.Of<ILocationNpcAuthorityState>(), relay.Object);

        var component = new Mock<ICoopMissionComponent>(MockBehavior.Strict);
        component.SetupGet(c => c.MissileHandler).Returns(Mock.Of<IMissileHandler>());
        component.SetupGet(c => c.AgentRegistry).Returns(registry);
        component.SetupGet(c => c.AgentMovementHandler).Returns(movement);
        component.SetupGet(c => c.CombatHitPresentationHandler).Returns(Mock.Of<ICombatHitPresentationHandler>());
        var logger = LogManager.GetLogger<BattlePeer>();
        var items = new ObjectManager(logger);
        new ItemObjectRegistry(logger, Mock.Of<IAutoRegistryFactory>(), items).RegisterAllObjects();
        damage = new BattleDamageRouter(network, broker, component.Object, session,
            new GuardedHitWindow(broker), new AgentNativeMountState(), repair,
            new BattleDamageDataMapper(items, new WeaponUsageResolver(items)), Mock.Of<IPuppetVisibilityDiagnostics>());
    }

    private static void ApplyPatches()
    {
        var assembly = typeof(BattleSpawnGate).Assembly;
        var harmony = new Harmony("coop.sandbox");
        var patch = assembly.GetType("GameInterface.Services.MapEvents.Patches.BattleBlowInterceptPatch", true);
        harmony.CreateClassProcessor(patch).Patch();
        // The historical control assembly predates charge authority.
        var charge = assembly.GetType("GameInterface.Services.MapEvents.Patches.BattleChargeInterceptPatch");
        if (charge != null)
        {
            harmony.CreateClassProcessor(charge).Patch();
            Console.WriteLine($"Enabled {charge.Name}");
        }
        foreach (var type in new[] { typeof(Vec2), typeof(Vec3) })
        {
            var surrogate = assembly.GetType($"GameInterface.Surrogates.{type.Name}Surrogate", true);
            RuntimeTypeModel.Default.Add(type, false).SetSurrogate(surrogate);
        }
    }

    public bool IsOwner(Agent actor) => registry.IsLocallyControlled(actor);

    public void Register(Agent actor, string owner, int id)
    {
        // Reserve adjacent deterministic identities for each actor and its optional mount.
        if (id < 1 || id > ushort.MaxValue / 2) throw new ArgumentOutOfRangeException(nameof(id));
        RegisterOne(actor, owner, (ushort)(2 * id - 1));
        if (actor.HasMount) RegisterOne(actor.MountAgent, owner, (ushort)(2 * id));
    }

    private void RegisterOne(Agent actor, string owner, ushort index)
    {
        var guid = new Guid(index, 0, 0, new byte[8]);
        if (!registry.TryRegisterAgent(owner, guid, index, actor, 1))
            throw new InvalidOperationException($"Cannot register agent {index} for {owner}");
    }

    public Action CapturePose(Agent actor, long sequence)
    {
        if (!registry.TryGetAgentInfo(actor, out var info) || !IsOwner(actor))
            throw new InvalidOperationException("Only the owner can publish a registered actor");
        CoopAgentInfo mount = null;
        if (actor.HasMount && !registry.TryGetAgentInfo(actor.MountAgent, out mount))
            throw new InvalidOperationException("Unregistered mount");
        var pose = new AgentData(actor, mountAgentId: mount?.AgentId ?? default,
            mountAuthorityRevision: mount?.AuthorityRevision);
        var packet = new MovementPacket(new[] { info.AgentId }, new[] { pose },
            info.CurrentAuthority, new[] { info.AuthorityRevision }, sequence);
        return () => network.SendAll(packet);
    }

    public bool TryGetTarget(Agent actor, out Vec3 position) =>
        movement.Interpolator.TryGetTargetFrame(actor, out position, out _, out _);

    // GameThread.RunSafe and broker subscribers can report an error without throwing to the mission.
    private void RecordError(string error) => Interlocked.CompareExchange(ref firstError, error, null);

    public void Tick(float time, float dt)
    {
        network.Time = time;
        GameThread.Instance.Update(TimeSpan.FromSeconds(dt));
        damage.Tick(dt);
        movement.Interpolator.Tick(dt);
    }

    public void Flush()
    {
        GameThread.Instance.Update(TimeSpan.Zero);
        damage.FlushForMissionEnd();
    }

    public void Dispose()
    {
        Observed.Dispose();
        damage.Dispose();
        movement.Dispose();
        context.Dispose();
        BattleSpawnGate.EndBattle();
        registry.Dispose();
        GameThread.Instance.UnmarkGameThread();
        OutputSinkManager.RemoveLogCallback(RecordError);
        OutputSinkManager.RemoveLogCallback(Console.WriteLine);
        if (firstError != null) throw new InvalidOperationException($"Co-op reported an error: {firstError}");
    }
}
