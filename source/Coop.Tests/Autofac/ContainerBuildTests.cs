using Common;
using Autofac;
using Common.Commands;
using Coop.Api.Commands;
using Common.LogicStates;
using Common.Network;
using Common.Network.Session;
using Coop.Core.Common.Configuration;
using Coop.Core.Client;
using Coop.Core.Client.Services.Discord;
using Coop.Core.Server;
using Coop.Core.Server.Services.Shutdown;
using Coop.Core.Server.Services.Telemetry;
using Coop.Tests.Mocks;
using GameInterface;
using GameInterface.Services.Missions;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Voice;
using Missions;
using Moq;
#if DEBUG || COOP_NAVAL
using GameInterface.Services.MapEvents;
using Missions.Battles;
#endif
#if COOP_NAVAL
using Missions.Naval;
using TaleWorlds.Core;
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Coop.Tests.Autofac
{
    public class ContainerBuildTests
    {
        [Fact]
        public void Client_Container_Build()
        {
            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule<ClientModule>();
            builder.RegisterModule<GameInterfaceModule>();
            using var container = builder.Build();

            Assert.NotNull(container);

            var client = container.Resolve<INetwork>();
            Assert.NotNull(client);
            Assert.NotNull(container.Resolve<IIssueCancellationCoordinator>());
            Assert.NotNull(container.Resolve<IIssueEndingCoordinator>());
            Assert.NotNull(container.Resolve<IVoiceClient>());
            Assert.NotNull(container.Resolve<global::GameInterface.Services.UI.CoopOptions.ICoopOptionsKeybinding>());
            Assert.NotNull(container.Resolve<global::GameInterface.Services.UI.CoopOptions.ICoopKeybindingPopupFactory>());
            Assert.NotNull(container.Resolve<IVoiceWindowFocus>());
            Assert.Equal("Not started", container.Resolve<IVoiceAudio>().Status);

            var logic = container.Resolve<ILogic>();
            Assert.NotNull(logic);

            // Only ServerModule registers the restart command, so a client console doesn't know it.
            Assert.False(container.Resolve<ICoopCommandRegistry>().Contains("coop.server.shutdown"));

            ICoopCommand[] registeredCommands = container.Resolve<IEnumerable<ICoopCommand>>().ToArray();
            Assert.Contains(registeredCommands, command =>
                $"{command.Prefix}.{command.Name}" == "coop.debug.workshop.set_workshop_custom_name");
            Assert.Contains(registeredCommands, command =>
                $"{command.Prefix}.{command.Name}" == "coop.debug.map_event.kms");
            Assert.Contains(registeredCommands, command =>
                $"{command.Prefix}.{command.Name}" == "coop.debug.hero.set_gold");
            Assert.Contains(registeredCommands, command =>
                $"{command.Prefix}.{command.Name}" == "coop.debug.kingdom.add_decision");

            ICoopCommand[] missionCommands = registeredCommands
                .Where(command => command.GetType().Assembly == typeof(MissionModule).Assembly)
                .ToArray();
#if DEBUG
            Assert.False(container.IsRegistered<IMissionMembershipRegistry>());
            ICoopCommandRegistry catalog = container.Resolve<ICoopCommandRegistry>();
            Assert.True(catalog.Contains("coop.debug.battle.hit_sound_fixture_route"));
            Assert.True(catalog.Contains("coop.debug.battle.hit_sound_fixture_state"));
            Assert.True(catalog.Contains("coop.debug.battle.hit_sound_trace"));
            Assert.Same(container.Resolve<IVoiceClient>(), container.Resolve<IVoiceSyntheticTest>());
            Assert.Equal(CoopCommandSide.Client, Assert.Single(registeredCommands,
                command => $"{command.Prefix}.{command.Name}" == "coop.debug.voice.synthetic").Side);
            Assert.Equal(61, missionCommands.Length);
            Assert.Contains(missionCommands, command => command.Name == "peer_state");
            Assert.Contains(missionCommands, command => command.Name == "controller_agents");
            Assert.Contains(missionCommands, command => command.Name == "drive_owned_agents");
            Assert.Contains(missionCommands, command => command.Name == "cancel_owned_agent_drive");
            Assert.Contains(missionCommands, command => command.Name == "owned_agent_drive_state");
            Assert.Equal(
                new[] { "arm_inactive_party_deficit", "disconnect", "drop_transport", "join_state" },
                registeredCommands
                    .Where(command => command.Prefix == "coop.debug.connection")
                    .Select(command => command.Name)
                    .OrderBy(name => name));
#else
            Assert.Equal(22, missionCommands.Length);
#endif
        }

#if COOP_NAVAL
        [Fact]
        public void Client_Container_WithNavalMissionModule_Build()
        {
            ContainerBuilder builder = new ContainerBuilder();
            // Missions.Naval only loads with NavalDLC co-op active, which also turns GameInterface's naval services on.
            builder.RegisterModule<ClientModule>();
            builder.RegisterModule<GameInterfaceModule>();
            // NavalAssemblyModule registers it in the game; registered directly here to test this module's services alone.
            builder.RegisterModule<NavalMissionModule>();
            bool previousNavalEnabled = ModInformation.IsNavalEnabled;
            ModInformation.IsNavalEnabled = true;
            IContainer built;
            try
            {
                built = builder.Build();
            }
            finally
            {
                ModInformation.IsNavalEnabled = previousNavalEnabled;
            }
            using var container = built;

            Assert.IsType<CoopNavalBattleLauncher>(container.Resolve<ICoopNavalBattleLauncher>());
            Assert.IsType<NavalShipEngine>(container.Resolve<INavalShipEngine>());
            Assert.IsType<NavalBattleServicesFactory>(container.Resolve<INavalBattleServicesFactory>());
            Assert.IsType<CoopShipSnapshotBuilder>(container.Resolve<ICoopShipSnapshotBuilder>());
            Assert.IsType<NavalAgentFormationAssigner>(container.Resolve<IAgentFormationAssigner>());
            // The launcher builds a spawner per side through this factory, with the per-battle arguments typed in.
            var npcFleets = container.Resolve<Func<IBattleSession, IBattleShipReplicator, BattleSideEnum, INavalNpcFleetSpawner>>();
            using (var npcFleet = npcFleets(Mock.Of<IBattleSession>(), Mock.Of<IBattleShipReplicator>(), BattleSideEnum.Attacker))
            {
                Assert.Equal(BattleSideEnum.Attacker, npcFleet.Side);
            }
#if DEBUG
            Assert.IsType<NavalDebugHulls>(container.Resolve<INavalDebugHulls>());
#endif

            ICoopCommand[] navalCommands = container.Resolve<IEnumerable<ICoopCommand>>()
                .Where(command => command.GetType().Assembly == typeof(NavalMissionModule).Assembly)
                .ToArray();
            Assert.Contains(navalCommands, command => $"{command.Prefix}.{command.Name}" == "coop.debug.naval.inspect");
            Assert.Contains(navalCommands, command => $"{command.Prefix}.{command.Name}" == "coop.debug.naval.rope_status");
        }
#endif

        [Fact]
        public void Server_Container_Build()
        {
            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule<ServerModule>();
            builder.RegisterModule<GameInterfaceModule>();
            RegisterMockServerTelemetry(builder);
            using var container = builder.Build();

            Assert.NotNull(container);

            var server = container.Resolve<INetwork>();
            Assert.NotNull(server);
            Assert.Same(container.Resolve<IIssueCancellationCoordinator>(), container.Resolve<IIssueCancellationCoordinator>());
            Assert.NotNull(container.Resolve<IIssueEndingCoordinator>());
            using (var session = container.BeginLifetimeScope())
            {
                Assert.NotSame(container.Resolve<IIssueCancellationCoordinator>(), session.Resolve<IIssueCancellationCoordinator>());
            }
            Assert.False(container.IsRegistered<IVoiceClient>());
            Assert.False(container.IsRegistered<IDiscordPresenceClient>());
            Assert.False(container.IsRegistered<IVoiceAudio>());

            var logic = container.Resolve<ILogic>();
            Assert.NotNull(logic);

            // The restart and kick commands are operator commands, so Release servers have them too.
            var commands = container.Resolve<ICoopCommandRegistry>();
            Assert.True(commands.Contains("coop.server.shutdown"));
            Assert.True(commands.Contains("coop.server.kick"));
            Assert.False(commands.Contains("coop.hosting.stop_if_empty"));
            Assert.Same(container.Resolve<IServerJoinAdmission>(), container.Resolve<IServerJoinAdmission>());
            Assert.Equal(ServerShutdownPhase.Idle, container.Resolve<IServerShutdownCoordinator>().Phase);

#if DEBUG
            Assert.False(container.IsRegistered<IVoiceSyntheticTest>());
            ICoopCommand[] registeredCommands = container.Resolve<IEnumerable<ICoopCommand>>().ToArray();
            Assert.DoesNotContain(registeredCommands, command => $"{command.Prefix}.{command.Name}" == "coop.debug.voice.synthetic");
            Assert.Equal(
                new[] { "join_state", "player_party_readiness", "restore_inactive_party", "stage_inactive_party" },
                registeredCommands
                    .Where(command => command.Prefix == "coop.debug.connection")
                    .Select(command => command.Name)
                    .OrderBy(name => name));
#endif
        }

        [Fact]
        public void Server_Container_AdvertisesMaintenanceStopWithSavedExitCapability()
        {
            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule(new ServerModule(Mock.Of<ISavedServerStop>()));
            builder.RegisterModule<GameInterfaceModule>();
            RegisterMockServerTelemetry(builder);
            using var container = builder.Build();

            Assert.True(container.Resolve<ICoopCommandRegistry>().Contains("coop.hosting.stop_if_empty"));
        }

        [Theory]
        [InlineData(ServerVisibility.FriendsOnly)]
        [InlineData(ServerVisibility.None)]
        public void Server_Container_UsesHostSelectedAdvertisementConfig(ServerVisibility visibility)
        {
            var selectedConfig = new SessionAdvertisementConfig { Visibility = visibility };
            ContainerBuilder builder = new ContainerBuilder();
            builder.RegisterModule<ServerModule>();
            builder.RegisterModule<GameInterfaceModule>();
            builder.RegisterInstance(selectedConfig).AsSelf().SingleInstance();
            RegisterMockServerTelemetry(builder);

            using var container = builder.Build();

            Assert.Same(selectedConfig, container.Resolve<SessionAdvertisementConfig>());
            Assert.Equal(visibility, container.Resolve<SessionAdvertisementConfig>().Visibility);
        }

        private static void RegisterMockServerTelemetry(ContainerBuilder builder)
        {
            builder.RegisterType<MockServerTelemetryUploader>()
                .As<IServerTelemetryUploader>()
                .As<IBattlesFoughtUploader>()
                .SingleInstance();
        }
    }
}
