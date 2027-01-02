using Autofac;
using Common;
using Common.BattleBenchmark;
using Coop.Api.Commands;
using Common.Logging;
using Common.Network.Session;
using Common.Serialization;
using GameInterface;
using GameInterface.Services.Locations;
using GameInterface.Services.Hideouts;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Modules;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Time.UI;
using GameInterface.Services.UI.PlayerNameplates;
using Missions.Agents;
using Missions.Agents.Handlers;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Missions.Agents.Voice;
using Missions.Battles;
using Missions.Battles.Benchmark;
using Missions.Data;
#if DEBUG
using Missions.Diagnostics;
#endif
using Missions.Locations;
using Missions.Hideouts;
using Missions.Missiles;
using Missions.Missiles.Handlers;
using Missions.Missiles.Patches;
using Missions.Services.Network;
using Missions.Taverns;
using Missions.Tournaments;
using Missions.Tournaments.Spectators;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assembly = System.Reflection.Assembly;

namespace Missions;

/// <summary>
/// Composition root for the mission/P2P stack. Lives in the Missions assembly alongside the services it
/// registers (the mesh client, mission context, agent registry, sync handlers) so the whole stack is
/// self-contained. Registered into the client container by <c>ClientModule</c>; standalone mission test
/// harnesses register it directly on top of the base services it depends on.
/// </summary>
public class MissionModule : Module
{
    internal const string MissilePatchCategory = "CoopMissilePatches";
    internal const string ShieldDamagePatchCategory = "CoopShieldDamagePatches";
    internal const string CombatHitPresentationPatchCategory = "CoopCombatHitPresentationPatches";
    internal const string AgentVoicePatchCategory = "CoopAgentVoicePatches";
    internal const string WeaponDropPatchCategory = "CoopWeaponDropPatches";
    internal const string WeaponPickupPatchCategory = "CoopWeaponPickupPatches";
    internal const string StationUsePatchCategory = "CoopStationUsePatches";
    internal const string HideoutPatchCategory = "CoopHideoutPatches";
    internal const string PuppetDeathPatchCategory = "CoopPuppetDeathPatches";

    protected override void Load(ContainerBuilder builder)
    {
#if DEBUG
        builder.RegisterType<SiegeInteractionDebugBehavior>().AsSelf()
            .As<ISiegeInteractionDebugBehavior>().InstancePerDependency();
        builder.RegisterType<AgentHitSoundFixtureHandler>().As<IAgentHitSoundFixtureHandler>()
            .SingleInstance().AutoActivate();
        builder.RegisterType<HeroCombatFixture>().As<IHeroCombatFixture>().SingleInstance().AutoActivate();
#endif
        builder.RegisterType<ReceivePathDiagnostics>().As<IReceivePathDiagnostics>().InstancePerDependency();
        builder.RegisterType<SiegeGateHitApplier>().As<ISiegeGateHitApplier>().InstancePerDependency();
        builder.RegisterType<RangedSiegeWeaponPresentation>().As<IRangedSiegeWeaponPresentation>().InstancePerDependency();
        builder.RegisterType<SiegeLadderPresentation>().As<ISiegeLadderPresentation>().InstancePerDependency();
        builder.RegisterType<MissionObjectPath>().As<IMissionObjectPath>().InstancePerDependency();
        base.Load(builder);

        // The container is one co-op session; child scopes own only transient mission graphs.
        builder.RegisterType<MissionLifetimeFactory>().As<IMissionLifetimeFactory>().SingleInstance();

        foreach (HarmonyPatchCategoryRegistration registration in CreatePatchCategoryRegistrations())
            builder.RegisterInstance(registration);

        builder.RegisterAssemblyTypes(typeof(MissionModule).Assembly)
            .Where(type => type.IsClass &&
                           !type.IsAbstract &&
                           typeof(ICoopCommand).IsAssignableFrom(type))
            .As<ICoopCommand>()
            .InstancePerDependency();

        builder.RegisterType<BattleBenchmarkRecorder>().As<IBattleBenchmarkRecorder>().SingleInstance();
        builder.RegisterType<BattleBenchmarkProcessSampler>().As<IBattleBenchmarkProcessSampler>().InstancePerDependency();
        builder.RegisterType<BattleBenchmarkMissionProbe>().As<IBattleBenchmarkMissionProbe>().InstancePerDependency();
        builder.RegisterType<JsonFileIO>().As<IJsonFileIO>().InstancePerDependency();
        builder.RegisterType<LiteNetP2PClient>().As<IBattleNetwork>().SingleInstance();
        builder.RegisterType<MovementSnapshotCodec>()
            .As<IMovementSnapshotCodec>()
            .InstancePerDependency();
        builder.RegisterType<MovementPacketCompressor>()
            .As<IMovementPacketCompressor>()
            .InstancePerDependency();
        builder.RegisterType<MovementNetworkSettings>()
            .As<IMovementNetworkSettings>()
            .InstancePerDependency();
        builder.RegisterType<MovementPriorityScheduler>()
            .As<IMovementPriorityScheduler>()
            .InstancePerDependency();
        builder.RegisterType<MovementDistanceBands>()
            .As<IMovementDistanceBands>()
            .InstancePerDependency();
        builder.RegisterType<MovementTrafficBudgetFactory>()
            .As<IMovementTrafficBudgetFactory>()
            .InstancePerDependency();
        builder.RegisterType<MovementRouteBackoff>()
            .As<IMovementRouteBackoff>()
            .InstancePerDependency();
        builder.RegisterType<MovementBatchSender>()
            .As<IMovementBatchSender>()
            .InstancePerDependency();
        builder.RegisterType<MovementRateController>()
            .As<IMovementRateController>()
            .InstancePerDependency();
        builder.RegisterType<BattleAgentSpawnBatchCodec>()
            .As<IBattleAgentSpawnBatchCodec>()
            .InstancePerDependency();
        builder.RegisterType<BattleDamageDataMapper>()
            .As<IBattleDamageDataMapper>()
            .InstancePerDependency();
        builder.RegisterType<MissionWeaponDataMapper>()
            .As<IMissionWeaponDataMapper>()
            .InstancePerDependency();
        builder.RegisterType<CompressedMovementPacketHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();
        builder.RegisterType<NoopSteamMissionBridge>().As<ISteamMissionBridge>().SingleInstance();
        builder.RegisterType<MissionMapTimeView>()
            .AsSelf()
            .InstancePerDependency();
        builder.RegisterType<PlayerNameplateMissionView>()
            .AsSelf()
            .InstancePerDependency();
        builder.RegisterType<PlayerNameplateControllerResolver>()
            .As<IPlayerNameplateControllerResolver>()
            .InstancePerDependency();
        builder.RegisterType<PlayerNameplateEligibility>()
            .As<IPlayerNameplateEligibility>()
            .InstancePerDependency();

        // MissionContext mirrors the server's instance membership and must live for the whole client
        // session (it subscribes to the MissionPeer* messages over the campaign connection), so it is a
        // single session instance, AutoActivated to subscribe up front. AsSelf for tests that resolve
        // the concrete type; As<IMissionContext> for LiteNetP2PClient and the membership handlers. It is
        // registered here (not via the IHandler auto-scan) because it no longer lives in the client
        // namespace the scan filters on — and registering it once keeps a single broker subscription.
        builder.RegisterType<MissionContext>()
            .AsSelf()
            .As<IMissionContext>()
            .SingleInstance()
            .AutoActivate();

        // Each mission resolves a fresh controller, mission component and set of sync handlers, so no agent or registry state from a previous mission leaks into the next.
        builder.RegisterType<CoopMissionComponent>().As<ICoopMissionComponent>().InstancePerDependency();
        // Per mission component, so hull identities never leak into the next mission.
        builder.RegisterType<NetworkShipRegistry>().As<INetworkShipRegistry>().InstancePerDependency();
        builder.RegisterType<BattleTeamResolver>().As<IBattleTeamResolver>().InstancePerDependency();
        builder.RegisterType<OwnedFormationReplicatorFactory>()
            .As<IOwnedFormationReplicatorFactory>()
            .InstancePerDependency();
        builder.RegisterType<BattlePlayerPartyResolver>().As<IBattlePlayerPartyResolver>().InstancePerDependency();
        builder.RegisterType<GuardedHitWindow>()
            .As<IGuardedHitWindow>()
            .InstancePerDependency();

        // The location P2P controller. Resolved as ILocationMissionBehavior by PlayerLocationEntryPatches
        // and attached to every opened location mission (tavern/indoor, town centre, castle courtyard,
        // village). Battles are not location missions and so are intentionally excluded. Each mission scope
        // gets a fresh controller and its view graph, which the lifetime factory disposes together.
        builder.RegisterType<CoopLocationsController>()
            .Keyed<CoopLocationsController>(MissionLifetimeFactory.MissionTag)
            .InstancePerMatchingLifetimeScope(MissionLifetimeFactory.MissionTag)
            .ExternallyOwned();
        // Resolve the patches' registry here, before the factory opens the child mission scope.
        builder.Register((context, parameters) => context.Resolve<IMissionLifetimeFactory>().Create<CoopLocationsController>(
                parameters.Concat(new[] { TypedParameter.From(context.Resolve<ILocationFightRegistry>()) })))
            .AsSelf().InstancePerDependency().ExternallyOwned();
        builder.Register(context =>
        {
            var controller = context.Resolve<CoopLocationsController>();
            return new ILocationMissionBehavior[]
            {
                controller.MapTimeView,
                controller.PlayerNameplateView,
                controller
            };
        }).As<IEnumerable<ILocationMissionBehavior>>().InstancePerDependency();

        // Location NPC spawn-batch codec (stateless). The per-mission session/binding map/components
        // are constructed by CoopLocationsController itself (composition-root style, mirroring
        // CoopBattleController) so they share one session instance.
        builder.RegisterType<LocationAgentSpawnBatchCodec>()
            .As<ILocationAgentSpawnBatchCodec>()
            .SingleInstance();
        builder.RegisterType<LocationMissionCharacterSpawner>()
            .As<ILocationMissionCharacterSpawner>()
            .InstancePerDependency();
        builder.RegisterType<LocationPartyPuppetRegistrar>()
            .As<ILocationPartyPuppetRegistrar>()
            .InstancePerDependency();
        builder.RegisterType<LocationControllerWithdrawalState>()
            .As<ILocationControllerWithdrawalState>()
            .InstancePerDependency();

        // BR-102 host-epoch receiver policy. InstancePerDependency so each CoopBattleController (one per
        // battle) is injected a FRESH policy whose accepted-epoch watermark starts clean and never leaks
        // across battles — the controller's per-battle lifetime is the watermark's natural reset. The
        // controller passes that ONE instance to BOTH siege replicators, so they SHARE a single watermark:
        // a superseded hosting generation is then dropped consistently across every host-authority message
        // type (engine placement and machine state/authority), not tracked independently per replicator.
        builder.RegisterType<HostEpochPolicy>()
            .As<IHostEpochPolicy>()
            .InstancePerDependency();

        // The field-battle P2P controller — the battle counterpart to CoopLocationsController. Transient so
        // each mission gets a fresh controller that is disposed with that mission. Attached to the mission by
        // CoopBattleBehaviorAttacher (below), never resolved by type from outside the Missions assembly.
        builder.RegisterType<CoopBattleController>()
            .Keyed<CoopBattleController>(MissionLifetimeFactory.MissionTag)
            .InstancePerMatchingLifetimeScope(MissionLifetimeFactory.MissionTag)
            .ExternallyOwned();
        builder.Register((context, parameters) => context.Resolve<IMissionLifetimeFactory>().Create<CoopBattleController>(parameters))
            .AsSelf().InstancePerDependency().ExternallyOwned();

        // Attaches the coop battle behaviors to a freshly opened battle mission. Resolved from the container
        // by BattleMissionEntryPatch (the native OpenBattleMission path) and injected into the coop launcher;
        // lives in Missions so it can name the concrete behavior types GameInterface cannot reference.
        // Stateless, so a single session instance is fine.
        builder.RegisterType<CoopBattleBehaviorAttacher>()
            .As<ICoopBattleBehaviorAttacher>()
            .SingleInstance();
        builder.RegisterType<PreferredBattleHosts>()
            .As<IPreferredBattleHosts>()
            .InstancePerDependency();
        // Holds the elections BattleHostHandler has not run yet, so it lives as long as that handler: one per
        // session container, which keeps each E2E game instance's holds apart.
        builder.RegisterType<PreferredBattleHostHold>()
            .As<IPreferredBattleHostHold>()
            .SingleInstance();
        builder.RegisterType<BattleSizeProvider>()
            .As<IBattleSizeProvider>()
            .InstancePerDependency();

        // Builds the coop field-battle mission (mirrors SandBoxMissions.OpenBattleMission with coop suppliers,
        // no deployment phase, and the coop behaviors attached). Resolved from the container by the GameInterface
        // battle flow (OpenAttackMission) as ICoopFieldBattleLauncher; lives in Missions so it can reference the
        // SandBox mission behaviors. Stateless, so a single session instance is fine.
        builder.RegisterType<CoopFieldBattleLauncher>()
            .As<ICoopFieldBattleLauncher>()
            .SingleInstance();

        builder.RegisterType<CoopHideoutMissionLauncher>()
            .As<ICoopHideoutMissionLauncher>()
            .SingleInstance();

        // Builds the coop walls-assault siege mission (mirrors SandBoxMissions.OpenSiegeMissionWithDeployment
        // with the same coop swaps). Resolved by the GameInterface battle flow as ICoopSiegeBattleLauncher.
        builder.RegisterType<CoopSiegeBattleLauncher>()
            .As<ICoopSiegeBattleLauncher>()
            .SingleInstance();

        builder.RegisterType<CoopTournamentController>()
            .Keyed<CoopTournamentController>(MissionLifetimeFactory.MissionTag)
            .InstancePerMatchingLifetimeScope(MissionLifetimeFactory.MissionTag)
            .ExternallyOwned();
        builder.Register((context, parameters) => context.Resolve<IMissionLifetimeFactory>().Create<CoopTournamentController>(parameters))
            .AsSelf().InstancePerDependency().ExternallyOwned();

        builder.RegisterType<TournamentSpectatorAgentManagerFactory>()
            .As<ITournamentSpectatorAgentManagerFactory>()
            .SingleInstance();

        builder.RegisterType<CoopTournamentLauncher>()
            .As<ICoopTournamentLauncher>()
            .SingleInstance();

        // Battle host election: elects on the server, stores the broadcast on clients, AutoActivated so it
        // subscribes up front on both. The assignment store itself (IBattleHostRegistry) is registered by
        // GameInterfaceModule — its handlers gate finalizes/conclusions on it too.
#if DEBUG
        builder.RegisterType<Diagnostics.MissionInspection>().As<Diagnostics.IMissionInspection>().InstancePerDependency();
#endif
        builder.RegisterType<BattleHostSuccession>().As<IBattleHostSuccession>().InstancePerDependency();
        builder.RegisterType<BattleHostHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();

        // Location NPC host election: elects on the server, stores the broadcast on clients, AutoActivated
        // so it subscribes up front on both. The assignment store itself (ILocationHostRegistry) is
        // registered by GameInterfaceModule. Deliberately separate from BattleHostHandler — each ignores
        // departures for instance ids its own registry does not hold.
        builder.RegisterType<LocationFightService>().As<ILocationFightService>().SingleInstance();
        builder.RegisterType<LocationHostHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();

        // [Server] Applies owner-reported battle casualties to the authoritative map-event roster.
        builder.RegisterType<BattleCasualtyHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();
        builder.RegisterType<BattleDebugRouteHandler>()
            .AsSelf()
            .SingleInstance()
            .AutoActivate();
        // Slots spawned agents into their team formation so vanilla's formation markers/order-targeting see
        // them. Injected into the battle spawn sub-services (stateless, so transient lifetime is moot).
        builder.RegisterType<AgentFormationAssigner>().As<IAgentFormationAssigner>().InstancePerDependency();
        builder.RegisterType<BattleAgentFader>().As<IBattleAgentFader>().InstancePerDependency();
        builder.RegisterType<PuppetMountStateRepairer>()
            .As<IPuppetMountStateRepairer>()
            .InstancePerDependency();
        builder.RegisterType<AgentNativeMountState>()
            .As<IAgentNativeMountState>()
            .InstancePerDependency();

        builder.RegisterType<NetworkAgentRegistry>().As<INetworkAgentRegistry>().SingleInstance();
        builder.RegisterType<NetworkWorldItemRegistry>().As<INetworkWorldItemRegistry>().SingleInstance();
        builder.RegisterType<MissileHandler>().As<IMissileHandler>().InstancePerDependency();
        builder.RegisterType<MissileOrientationCodec>().As<IMissileOrientationCodec>().InstancePerDependency();
        builder.RegisterType<MissilePickupArbiter>().As<IMissilePickupArbiter>().InstancePerDependency();
        builder.RegisterType<NavalDeckMovementProbe>().As<INavalDeckMovementProbe>().InstancePerDependency();
        builder.RegisterType<AgentMovementHandler>().As<IAgentMovementHandler>().InstancePerDependency();
        builder.RegisterType<AgentVisualActionAccessor>()
            .As<IAgentVisualActionAccessor>()
            .InstancePerDependency();
        builder.RegisterType<RemoteAgentActionProcessor>()
            .As<IRemoteAgentActionProcessor>()
            .InstancePerDependency();
        builder.RegisterType<GuardReactionActionResolver>()
            .As<IGuardReactionActionResolver>()
            .InstancePerDependency();
        builder.RegisterType<GuardReactionHandler>()
            .As<IGuardReactionHandler>()
            .InstancePerDependency();
        builder.RegisterType<AgentActionHandler>().As<IAgentActionHandler>().InstancePerDependency();
        builder.RegisterType<VanillaOrderVoiceService>()
            .As<IVanillaOrderVoiceService>()
            .InstancePerDependency();
        // Voice, movement and equipment updates retry the same pending gestures within this mission.
        builder.RegisterType<OrderPresentationApplier>()
            .As<IOrderPresentationApplier>()
            .InstancePerLifetimeScope();
        // Voice and gesture patches resolve the same order scope from the session container.
        builder.RegisterType<OrderVoiceContext>()
            .As<IOrderVoiceContext>()
            .SingleInstance();
        builder.RegisterType<AgentVoiceHandler>().As<IAgentVoiceHandler>().InstancePerDependency();
        builder.RegisterType<WeaponDropWorldItemSpawner>()
            .As<IWeaponDropWorldItemSpawner>()
            .InstancePerDependency();
        builder.RegisterType<DeathDropTracker>().As<IDeathDropTracker>().InstancePerDependency();
        builder.RegisterType<WeaponDropClock>().As<IWeaponDropClock>().InstancePerDependency();
        builder.RegisterType<MissionWeaponMatcher>().As<IMissionWeaponMatcher>().InstancePerDependency();
        builder.RegisterType<WeaponDropHandler>().As<IWeaponDropHandler>().InstancePerDependency();
        builder.RegisterType<WeaponPickupHandler>().As<IWeaponPickupHandler>().InstancePerDependency();
        builder.RegisterType<ShieldDamageHandler>().As<IShieldDamageHandler>().InstancePerDependency();
        builder.RegisterType<CombatHitPresentationHandler>()
            .As<ICombatHitPresentationHandler>()
            .InstancePerDependency();
        builder.RegisterType<AgentDeathHandler>().As<IAgentDeathHandler>().InstancePerDependency();
    }

    internal static IEnumerable<HarmonyPatchCategoryRegistration> CreatePatchCategoryRegistrations()
    {
#if DEBUG
        yield return new HarmonyPatchCategoryRegistration(
            typeof(SiegeInteractionDebugBehavior).Assembly, "CoopSiegeInteractionDebug");
#endif
        yield return new HarmonyPatchCategoryRegistration(typeof(HideoutDepletionPatch).Assembly, HideoutPatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(AddMissileAuxPatch).Assembly,
            MissilePatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(ShieldDamagePatch).Assembly,
            ShieldDamagePatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(MeleeHitPresentationPatch).Assembly,
            CombatHitPresentationPatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(AgentVoicePatch).Assembly,
            AgentVoicePatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(AgentDropPatch).Assembly,
            WeaponDropPatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(AgentPickupPatch).Assembly,
            WeaponPickupPatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(ReplicatedPilotPointPatch).Assembly,
            StationUsePatchCategory);
        yield return new HarmonyPatchCategoryRegistration(
            typeof(PuppetDeathPatch).Assembly,
            PuppetDeathPatchCategory);
    }
}
