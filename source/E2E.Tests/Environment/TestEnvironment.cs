using Common;
using Autofac;
using Common.Messaging;
using Common.Network;
using Common.Serialization;
using Common.Tests.Utils;
using Coop.Core.Client;
using Coop.Core.Server;
using Coop.Core.Server.Services.Telemetry;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface;
using GameInterface.Policies;
using GameInterface.Services.Addons;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Tests.Services.Issues;
using Missions;
using Missions.Agents.Handlers;
using Missions.Battles;
using Missions.Services.Network;
using System.Diagnostics;
using Xunit.Abstractions;
using MockServerTelemetryUploader = Coop.IntegrationTests.Environment.Mock.MockServerTelemetryUploader;

namespace E2E.Tests.Environment;

/// <summary>
/// Environment used for integration testing
/// </summary>
public class TestEnvironment
{
    public EnvironmentInstance Server { get; }

    public IEnumerable<EnvironmentInstance> Clients { get; }

    private IContainer container;
    public IContainer Container => container;

    private readonly TestNetworkRouter networkOrchestrator = new();
    private readonly VirtualNetworkScheduler meshScheduler = new();
    private readonly MeshNetworkRouter meshOrchestrator;

    private readonly bool registerGameInterface;
    private readonly Action<ContainerBuilder>? configureDependencies;

    /// <summary>
    /// Constructor for TestEnvironment
    /// </summary>
    /// <param name="numClients">Number of clients to create, defaults to 2 clients</param>
    public TestEnvironment(ITestOutputHelper output, int numClients = 2, bool registerGameInterface = false,
        Action<ContainerBuilder>? configureDependencies = null)
    {
        this.registerGameInterface = registerGameInterface;
        this.configureDependencies = configureDependencies;
        meshOrchestrator = new MeshNetworkRouter(meshScheduler);

        Server = CreateServer(output);

        var serverNetwork = Server.Container.Resolve<MockServer>();

        var clients = new EnvironmentInstance[numClients];
        for (int i = 0; i < numClients; i++)
        {
            clients[i] = CreateClient(output);
            serverNetwork.AddPeer(clients[i].NetPeer);
        }

        Clients = clients;
    }

    private EnvironmentInstance CreateClient(ITestOutputHelper output)
    {
        var builder = new ContainerBuilder();

        builder.RegisterModule<ClientModule>();
        builder.RegisterType<MockClient>().AsSelf().As<INetwork>().As<ICoopClient>().SingleInstance();

        // Override the real LiteNetP2PClient mesh with the in-process mock so battle (spawn / control) mesh
        // traffic routes between client instances. Inert for campaign tests, which never resolve IBattleNetwork.
        builder.RegisterInstance(meshOrchestrator).AsSelf().SingleInstance();
        builder.RegisterType<MockBattleNetwork>().AsSelf().As<IBattleNetwork>().SingleInstance();

        builder.RegisterType<ClientInstance>().AsSelf();

        AddSharedDependencies(builder);

        configureDependencies?.Invoke(builder);
        container = BuildWithNavalServices(builder);

        var instance = container.Resolve<ClientInstance>()!;

        networkOrchestrator.AddClient(instance);
        meshOrchestrator.AddClient(instance, (MockBattleNetwork)instance.Resolve<IBattleNetwork>());

        return instance;
    }

    private EnvironmentInstance CreateServer(ITestOutputHelper output)
    {
        var builder = new ContainerBuilder();

        builder.RegisterModule<ServerModule>();
        builder.RegisterType<MockServer>().AsSelf().As<INetwork>().As<ICoopServer>().SingleInstance();
        builder.RegisterType<ServerInstance>().AsSelf();

        AddSharedDependencies(builder);
        builder.RegisterType<MockServerTelemetryUploader>()
            .As<IServerTelemetryUploader>()
            .As<IBattlesFoughtUploader>()
            .SingleInstance();

        configureDependencies?.Invoke(builder);
        container = BuildWithNavalServices(builder);

        var instance = container.Resolve<ServerInstance>()!;

        networkOrchestrator.AddServer(instance);

        return instance;
    }

    // Naval sync is tested here with fakes, so the modules register it; the flag goes back for the run itself.
    private static IContainer BuildWithNavalServices(ContainerBuilder builder)
    {
        bool previous = ModInformation.IsNavalEnabled;
        ModInformation.IsNavalEnabled = true;
        try
        {
            return builder.Build();
        }
        finally
        {
            ModInformation.IsNavalEnabled = previous;
        }
    }

    private ContainerBuilder AddSharedDependencies(ContainerBuilder builder)
    {
        if (registerGameInterface)
        {
            builder.RegisterModule<GameInterfaceModule>();

            // In every environment, because AutoSync builds its generated assembly once per process
            builder.RegisterModule(new AddonAssemblyModule(new FixedCoopAddonLoader(new E2E.TestAddon.TestAddon())));
        }

        builder.RegisterInstance(TestQuestFeatureFlag.On).As<IQuestFeatureFlag>();

        builder.RegisterInstance(networkOrchestrator).AsSelf().SingleInstance();
        builder.RegisterInstance(meshScheduler)
            .AsSelf()
            .As<IVirtualNetworkScheduler>()
            .SingleInstance();
        builder.RegisterType<MockAgentVisualActionAccessor>()
            .As<IAgentVisualActionAccessor>()
            .InstancePerDependency();
        builder.RegisterType<MockGuardReactionActionResolver>()
            .As<IGuardReactionActionResolver>()
            .InstancePerDependency();
        builder.RegisterInstance(new FixedBattleSizeProvider(1000))
            .As<IBattleSizeProvider>();
        // The wall-clock receiver-cap heartbeat sends from a timer thread into the single-threaded mesh scheduler, and
        // deadlocks teardown: Dispose waits for that callback while holding the GameInstance lock it is blocked on.
        builder.Register(context => new MovementRateController(
                context.Resolve<IBattleNetwork>(),
                context.Resolve<IMessageBroker>(),
                context.Resolve<IControllerIdProvider>(),
                context.Resolve<IMissionContext>(),
                Stopwatch.GetTimestamp,
                Stopwatch.Frequency,
                MovementRateController.ReadFrameLimitHz,
                enableHeartbeat: false,
                context.Resolve<IMovementNetworkSettings>()))
            .As<IMovementRateController>()
            .InstancePerDependency();

        builder.RegisterType<TestMessageBroker>().AsSelf().As<IMessageBroker>().SingleInstance();
        builder.RegisterType<TestPolicy>().As<ISyncPolicy>().SingleInstance();
        builder.RegisterType<SerializableTypeMapper>().As<ISerializableTypeMapper>().SingleInstance();
        //builder.RegisterType<SurrogateCollection>().As<ISurrogateCollection>().SingleInstance().AutoActivate();

        return builder;
    }

    private sealed class FixedBattleSizeProvider : IBattleSizeProvider
    {
        private readonly int battleSize;

        public FixedBattleSizeProvider(int battleSize)
        {
            this.battleSize = battleSize;
        }

        public int GetBattleSize() => battleSize;
    }
}

