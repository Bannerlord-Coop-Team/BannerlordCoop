using Autofac;
using Coop.Api.Commands;
using Common.LogicStates;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Session;
using Common.PacketHandlers;
using Coop.Core.Client.Policies;
using Coop.Core.Client.Services.Discord;
using Coop.Core.Client.Services.Kingdoms;
using Coop.Core.Client.Services.MobileParties;
using Coop.Core.Client.Services.Session;
using Coop.Core.Client.Services.SiegeEvents;
using Coop.Core.Client.States;
using Coop.Core.Common;
using Coop.Core.Common.Configuration;
#if DEBUG
using Coop.Core.Client.Services.Voice;
using Coop.Core.Common.Commands;
#endif
using Coop.Core.Common.Session;
using Coop.Steam;
using GameInterface.Policies;
using GameInterface.Services.Voice;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions;
using GameInterface.Services.UI.CoopOptions.Providers.VoiceTab;
using Missions.Services.Voice;
using LiteNetLib;
using Missions;
using Missions.Services.Network;
using System.Runtime.CompilerServices;

namespace Coop.Core.Client;

/// <summary>
/// Client state DI container
/// </summary>
public class ClientModule : CommonModule
{
    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        builder.RegisterModule<MissionModule>();
        // Client-only, so registered here: ServerModule loads MissionModule too, where it would sit beside ServerRelayPacketHandler.
        builder.RegisterType<ClientRelayPacketHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();
        builder.RegisterType<SiegeCasualtyDecoder>().As<ISiegeCasualtyDecoder>().InstancePerDependency();
        builder.RegisterType<VoiceSceneSource>().As<IVoiceSceneSource>().InstancePerDependency();
        builder.RegisterType<VoiceGameInput>().As<IVoiceGameInput>().InstancePerDependency();
        builder.RegisterType<VoiceWindowFocus>().As<IVoiceWindowFocus>().InstancePerDependency();
        builder.RegisterType<CoopKeybindingPopupFactory>().As<ICoopKeybindingPopupFactory>().InstancePerDependency();
        builder.RegisterType<CoopOptionsKeybinding>().As<ICoopOptionsKeybinding>().InstancePerDependency();
        builder.RegisterType<OpusVoiceCodecFactory>().As<IVoiceCodecFactory>().InstancePerDependency();
        builder.RegisterType<WindowsVoiceDeviceFactory>().As<IVoiceDeviceFactory>().InstancePerDependency();
        builder.RegisterType<WindowsVoiceCaptureFactory>().As<IVoiceCaptureFactory>().InstancePerDependency();
        builder.RegisterType<VoiceAudio>().As<IVoiceAudio>().SingleInstance();
        builder.RegisterType<VoiceClient>().As<IVoiceClient>()
#if DEBUG
            .As<IVoiceSyntheticTest>()
#endif
            .SingleInstance();
        builder.RegisterType<VoiceSpeakerNameResolver>().As<IVoiceSpeakerNameResolver>().InstancePerDependency();
        builder.RegisterType<VoiceSpeakingOverlay>().As<IVoiceSpeakingOverlay>().SingleInstance();
        builder.RegisterType<VoiceOptionsTabProvider>().As<ICoopOptionsTabProvider>().InstancePerDependency();

#if DEBUG
        builder.RegisterType<VoiceSyntheticTestCommand>().As<ICoopCommand>().InstancePerDependency();
        builder.RegisterType<JoinDebugCommands.JoinStateCoopCommand>().As<ICoopCommand>().InstancePerDependency();
        builder.RegisterType<JoinDebugCommands.ArmInactivePartyDeficitCoopCommand>().As<ICoopCommand>().InstancePerDependency();
        builder.RegisterType<JoinDebugCommands.DisconnectCoopCommand>().As<ICoopCommand>().InstancePerDependency();
        builder.RegisterType<JoinDebugCommands.DropTransportCoopCommand>().As<ICoopCommand>().InstancePerDependency();
#endif

        builder.RegisterModule<DiscordPresenceModule>();
        builder.RegisterType<ClientContext>().AsSelf().SingleInstance();
        builder.RegisterType<ClientLogic>().As<ILogic>().As<IClientLogic>().SingleInstance();
        builder.RegisterType<CoopClient>()
#if DEBUG
            .As<IClientTransportDrop>()
#endif
            .As<ICoopClient>().As<INetwork>().As<IRelayNetwork>().As<INetEventListener>().SingleInstance();
        builder.RegisterType<PlayerPartyTroopXpBaselineApplier>()
            .As<IPlayerPartyTroopXpBaselineApplier>()
            .InstancePerDependency();
        builder.RegisterType<AllianceOfferPendingApplier>()
            .As<IAllianceOfferPendingApplier>()
            .InstancePerDependency();
        builder.RegisterType<PeaceOfferPendingApplier>()
            .As<IPeaceOfferPendingApplier>()
            .InstancePerDependency();

        // Policies
        builder.RegisterType<ClientSyncPolicy>().As<ISyncPolicy>().SingleInstance();

        // Steam registrations only when the boot probe found Steam, so tests and non-Steam installs never load Steamworks types.
        if (SessionDiscovery.SteamAvailable)
        {
            RegisterSteamSessionServices(builder);
        }
        else
        {
            builder.RegisterType<NoopSessionAdvertiser>().As<ISessionAdvertiser>().SingleInstance();
            builder.RegisterType<NoopSessionTunnelHost>().As<ISessionTunnelHost>().SingleInstance();
        }

        builder.RegisterType<RentedServerLocator>().As<IRentedServerLocator>().SingleInstance();
        builder.RegisterType<ConfiguredSessionJoinInfoSource>().As<ISessionJoinInfoSource>().SingleInstance();
        builder.RegisterType<SessionAdvertisementConfig>().AsSelf().SingleInstance();

        // Keeps the module resolvable on its own; a session container registers the real intent.
        builder.Register(_ => JoinAttemptPresentation.For(JoinIntent.PlayerDirect))
            .AsSelf()
            .SingleInstance();

        RegisterAllTypesWithInterface<ClientModule, IHandler>(builder, autoInstantiate: true);
        RegisterAllTypesWithInterface<ClientModule, IPacketHandler>(builder, autoInstantiate: true);
    }

    // The tunnel transport's layout embeds Steamworks value types, so mentioning it in Load
    // would pull in Steamworks.NET while JIT-compiling Load even when the Steam branch is
    // never taken; this non-inlined helper is only compiled once Steam is known to be present.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterSteamSessionServices(ContainerBuilder builder)
    {
        builder.RegisterInstance(SteamBoot.JoinListener)
            .As<ISteamLobbyMembership>()
            .ExternallyOwned();
        builder.RegisterType<SteamLobbyApi>()
            .As<ISteamLobbyApi>()
            .As<ISteamPublicLobbyApi>()
            .SingleInstance();
        builder.RegisterType<SteamLobbyAdvertiser>().As<ISessionAdvertiser>().SingleInstance();
        builder.RegisterType<SessionLobbyMembershipHandler>().AsSelf().SingleInstance().AutoActivate();
        builder.RegisterType<SteamNetworkingTunnelTransport>().As<ISteamTunnelTransport>().SingleInstance();
        builder.RegisterType<SteamTunnelHost>().As<ISessionTunnelHost>().SingleInstance();
        builder.RegisterType<SteamMissionBridge>().As<ISteamMissionBridge>().SingleInstance();
    }
}
