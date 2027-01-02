using GameInterface.Services.AdvancedStart;
using GameInterface.Services.CharacterObjects;
using GameInterface.Services.Clans;
using GameInterface.Services.Heroes.RomanceFlow;
using GameInterface.Services.UI.CoopOptions.Providers.UITab;
using Autofac;
using Autofac.Core;
using Autofac.Core.Registration;
using Autofac.Core.Resolving.Pipeline;
using Common;
using Common.Commands;
using Coop.Api.Commands;
using Common.Logging;
using Common.PacketHandlers;
using GameInterface.AutoSync;
using GameInterface.Configuration;
using GameInterface.Registry;
using GameInterface.Serialization;
using GameInterface.Services;
using GameInterface.Services.Addons;
using GameInterface.Services.Addons.Commands;
using GameInterface.Services.Villages;
using GameInterface.Services.Settlements;
using GameInterface.Services.Armies;
using GameInterface.Services.Alleys;
using GameInterface.Services.Bandits;
using GameInterface.Services.Barters;
using GameInterface.Services.BugReporting;
using GameInterface.Services.Chat;
using GameInterface.Services.CultureObjects;
using GameInterface.Services.Entity;
using GameInterface.Services.GameDebug.Metrics;
using GameInterface.Services.GameMenus;
using GameInterface.Services.Heroes;
using GameInterface.Services.Heroes.Commands;
using GameInterface.Services.Heroes.Interfaces;
using GameInterface.Services.Hideouts;
using GameInterface.Services.Inventory;
using GameInterface.Services.Issues;
using GameInterface.Services.ItemObjects;
using GameInterface.Services.Kingdoms;
using GameInterface.Services.Kingdoms.Patches;
using GameInterface.Services.LiveTesting;
using GameInterface.Services.Locations;
using GameInterface.Services.Locations.Conversations;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.MapEventParties;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Logging;
#if DEBUG
using GameInterface.Services.MapEvents.NavalScenarios;
#endif
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.MapEvents.PlayerPartyInteractions;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MobileParties;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.MobileParties.Commands;
using GameInterface.Services.MobilePartyAIs;
using GameInterface.Services.Modules;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Party;
using GameInterface.Services.Players;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.MapEventComponents;
using GameInterface.Services.AnchorPoints.Handlers;
using GameInterface.Services.MapEventComponents.Handlers;
using GameInterface.Services.Ferries;
using GameInterface.Services.Ferries.Handlers;
using GameInterface.Services.Ferries.Interfaces;
using GameInterface.Services.Rafts.Commands;
using GameInterface.Services.Rafts.Handlers;
using GameInterface.Services.Rafts.Interfaces;
using GameInterface.Services.Ships;
using GameInterface.Services.Ships.Handlers;
using GameInterface.Services.SiegeEvents.Handlers;
using GameInterface.Services.Ships.Figureheads;
using GameInterface.Services.Ships.ShipHulls;
using GameInterface.Services.Ships.ShipSlots;
using GameInterface.Services.Ships.ShipUpgradePieces;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Commands;
using GameInterface.Services.Stances;
using GameInterface.Services.Time;
using GameInterface.Services.Tournaments;
using GameInterface.Services.TroopRosters;
using GameInterface.Services.TroopRosters.Logging;
using GameInterface.Services.UI.CoopOptions.Providers;
using GameInterface.Services.UI.CoopOptions.Providers.BugReportTab;
using GameInterface.Services.UI.CoopOptions.Providers.ChatTab;
using GameInterface.Services.UI.CoopOptions.Providers.KillFeedTab;
using GameInterface.Services.UI.CoopOptions.Providers.MapTimeTab;
using GameInterface.Services.UI.CoopOptions.Providers.NetworkTab;
using GameInterface.Services.UI.CoopOptions.Providers.PlayerNameplatesTab;
using GameInterface.Services.UI.BugReporting;
using GameInterface.Services.UI.Patches;
using GameInterface.Services.UI.Notifications;
using GameInterface.Services.Workshops;
using GameInterface.Surrogates;
using GameInterface.Utils;
using GameInterface.Utils.Commands;
using HarmonyLib;
using Serilog;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using Assembly = System.Reflection.Assembly;

namespace GameInterface;

public class GameInterfaceModule : Module
{
    // TODO move to config
    public const string HarmonyId = "Bannerlord.Coop";

    // GameInterface's War Sails types that the scanning registrations skip while NavalDLC co-op is off. Load registers its
    // naval patch category, naval registries and explicit naval registrations behind ModInformation.IsNavalEnabled instead.
    internal static readonly Type[] NavalOnlyTypes =
    {
        typeof(ShipSync),
        typeof(ShipRegistry),
        typeof(ShipHullRegistry),
        typeof(FigureheadRegistry),
        typeof(ShipSlotRegistry),
        typeof(ShipUpgradePieceRegistry),
        typeof(BlockadeBattleEventComponentRegistry),
        typeof(LootShipHoldHandler),
        typeof(NavalNpcFleetAttemptHandler),
        typeof(LootShipsHandler),
        typeof(ShipPiecesHandler),
        typeof(PlayerRaftHandler),
        typeof(AnchorPointHandler),
        typeof(PlayerBlockadeHandler),
        typeof(SiegeBlockadeHandler),
        typeof(PlayerRaftFleetInterface),
        typeof(RaftDebugCommands.StrandOnRaftCoopCommand),
        typeof(PlayerFerryHandler),
        typeof(PlayerFerryInterface),
        typeof(PlayerFerryTracker),
#if DEBUG
        typeof(NavalScenarioClientHandler),
        typeof(NavalScenarioRejoinHandler),
        typeof(NavalScenarioCoopCommand),
        typeof(StartNavalCoopCommand),
#endif
    };

    private static readonly Harmony harmony = new Harmony(HarmonyId);

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterInstance(harmony).As<Harmony>().SingleInstance();
        builder.RegisterInstance(new CoopLogFile(null))
            .As<ICoopLogFile>()
            .SingleInstance()
            .PreserveExistingDefaults();
        builder.Register(_ => new CancellationTokenSource())
            .SingleInstance()
            .PreserveExistingDefaults();

        builder.RegisterType<SurrogateCollection>().As<ISurrogateCollection>().SingleInstance().AutoActivate();

        builder.RegisterType<CoopCommandArgsFactory>().As<ICoopCommandArgsFactory>().InstancePerDependency();
        builder.RegisterType<CommandObjectResolver>().As<ICommandObjectResolver>().InstancePerDependency();
        builder.RegisterType<RglCommandLineRegistry>().As<IRglCommandLineRegistry>().InstancePerDependency();
        builder.RegisterType<ModPatchInventory>().As<IModPatchInventory>().InstancePerDependency();
        builder.RegisterType<TaleWorldsLoadedModuleProvider>().As<ILoadedModuleProvider>().InstancePerDependency();
        builder.RegisterType<CoopCommandRegistry>().As<ICoopCommandRegistry>().SingleInstance();
        builder.RegisterAssemblyTypes(typeof(GameInterfaceModule).Assembly)
            .Where(type => type.IsClass &&
                           !type.IsAbstract &&
                           typeof(ICoopCommand).IsAssignableFrom(type) &&
                           // AddonAssemblyModule registers it with the addon list it needs
                           type != typeof(AddonListCommand) &&
                           ShouldRegister(type))
            .As(type => type.GetInterfaces()
                .Where(interfaceType => interfaceType != typeof(ICoopCommand)))
            .As<ICoopCommand>()
            .InstancePerDependency();
        builder.RegisterType<CoopCommandLineRegistrar>()
            .As<ICoopCommandLineRegistrar>()
            .SingleInstance()
            .AutoActivate();

        builder.RegisterType<GameInterfacePatchInstaller>().As<IGameInterfacePatchInstaller>().InstancePerDependency();
        builder.RegisterType<QuestJournalOwnerResolver>().As<IQuestJournalOwnerResolver>().InstancePerDependency();
        builder.RegisterType<GameInterface>().As<IGameInterface>().SingleInstance().AutoActivate();
        // mod-config.json: one lazy read per session container (see IModConfig).
        builder.RegisterType<ModConfig>().As<IModConfig>().SingleInstance();
        builder.RegisterType<NavalSaveCompatibility>().As<INavalSaveCompatibility>().InstancePerDependency();
        builder.RegisterType<BinaryPackageFactory>().As<IBinaryPackageFactory>().SingleInstance();
        builder.RegisterType<GameItemList>().As<IGameItemList>().SingleInstance();
        builder.RegisterType<ControllerIdProvider>().As<IControllerIdProvider>().SingleInstance();
        builder.RegisterType<TimeControlModeConverter>().As<ITimeControlModeConverter>().SingleInstance();
        builder.RegisterType<OrderAttackRule>().As<IOrderAttackRule>().InstancePerDependency();
        builder.RegisterType<MarriageCompletion>().As<IMarriageCompletion>().InstancePerDependency();
        builder.RegisterType<RomanceRetryHistory>().As<IRomanceRetryHistory>().SingleInstance();
        builder.RegisterType<RomanceRetryCooldown>().As<IRomanceRetryCooldown>().InstancePerDependency();
        builder.RegisterType<Services.Crime.CrimeRatingService>().As<Services.Crime.ICrimeRatingService>().InstancePerDependency();
        builder.RegisterType<PlayerManager>().As<IPlayerManager>().SingleInstance();
        builder.RegisterType<RelativeCreator>().As<IRelativeCreator>().InstancePerDependency();
        builder.RegisterType<HideoutPreparation>().As<IHideoutPreparation>().InstancePerDependency();
        builder.RegisterType<TradeSettlement>().As<ITradeSettlement>().InstancePerDependency();
        builder.RegisterType<TournamentMatchResultBuilder>().As<ITournamentMatchResultBuilder>().InstancePerDependency();
        builder.RegisterType<WeaponUsageResolver>().As<IWeaponUsageResolver>().InstancePerDependency();
        builder.RegisterType<TroopSelectionRules>().As<ITroopSelectionRules>().InstancePerDependency();
        builder.RegisterType<TroopSelectionEntries>().As<ITroopSelectionEntries>().InstancePerDependency();
        // The battle path only reads the keep roster; its writes go through ISiegeKeepStage.
        builder.Register<ISiegeKeepRoster>(context => context.Resolve<ISiegeKeepTroopSelection>());
        builder.RegisterType<PartyConfigurationService>().As<IPartyConfigurationService>().InstancePerDependency();
        builder.RegisterType<BugReportService>().As<IBugReportService>().SingleInstance().AutoActivate();
        builder.RegisterType<BugReportOverlay>().As<IBugReportOverlay>().SingleInstance();
        builder.RegisterType<CoopLogSnapshotProvider>().As<ICoopLogSnapshotProvider>().InstancePerDependency();
        builder.RegisterType<BugReportServerSaveProvider>().As<IBugReportServerSaveProvider>().InstancePerDependency();
        builder.RegisterType<BugReportArchiveBuilder>().As<IBugReportArchiveBuilder>().InstancePerDependency();
        builder.RegisterType<BugReportLogValidator>().As<IBugReportLogValidator>().InstancePerDependency();
        builder.RegisterType<BugReportUploader>().As<IBugReportUploader>().InstancePerDependency();
        builder.RegisterType<BugReportLogSharingPreference>().As<IBugReportLogSharingPreference>().InstancePerDependency();
        builder.RegisterType<BugReportSubmissionConsent>().As<IBugReportSubmissionConsent>().InstancePerDependency();
        builder.RegisterType<UIOptionsTabProvider>().As<ICoopOptionsTabProvider>().InstancePerDependency();
        builder.RegisterType<NetworkOptionsTabProvider>().As<ICoopOptionsTabProvider>().InstancePerDependency();
        foreach (var startType in VanillaAdvancedStartType.All)
            builder.RegisterInstance(startType).As<IAdvancedStartType>();
        builder.RegisterAssemblyTypes(typeof(GameInterfaceModule).Assembly)
            .Where(type => type.IsClass &&
                           !type.IsAbstract &&
                           typeof(IAdvancedStartModifier).IsAssignableFrom(type) &&
                           ShouldRegister(type))
            .As<IAdvancedStartModifier>()
            .InstancePerDependency();
        builder.RegisterType<LocalMovementBandwidth>().As<ILocalMovementBandwidth>().InstancePerDependency();
        // Only naval battle services use it. Also in the server container, which never opens a naval battle; the patch
        // itself refuses to install on a server.
        if (ModInformation.IsNavalEnabled)
            builder.RegisterType<WaterClock>().As<IWaterClock>().InstancePerDependency();
        builder.RegisterType<ChatPlayerName>().As<IChatPlayerNameResolver>().InstancePerDependency();
        builder.RegisterType<ChatFactionMembership>().As<IChatFactionMembership>().InstancePerDependency();
        builder.RegisterType<ChatEventLog>().As<IChatEventLog>().InstancePerDependency();
        // The handler keeps whether registrations are pending, so the service is that same instance.
        builder.Register(context => context.Resolve<SavedPlayerPartyMatcher>()).As<ISavedPlayerPartyMatcher>();
        builder.RegisterType<PlayerPartyRestorer>().As<IPlayerPartyRestorer>().InstancePerDependency();
        builder.RegisterType<PlayerCreationRollback>().As<IPlayerCreationRollback>().InstancePerDependency();
        builder.RegisterType<ServerPlayerUnstuck>().As<IServerPlayerUnstuck>().InstancePerDependency();
        builder.RegisterType<PartyNavigationRepair>().As<IPartyNavigationRepair>().InstancePerDependency();
        builder.RegisterType<PredictedPathReconciler>().As<IPredictedPathReconciler>().InstancePerDependency();
        builder.RegisterType<MobilePartyBehaviorSnapshot>().As<IMobilePartyBehaviorSnapshot>().InstancePerDependency();
        builder.RegisterType<PartyBehaviorWireMapper>().As<IPartyBehaviorWireMapper>().InstancePerDependency();
        builder.RegisterType<PartyPositionAuthority>().As<IPartyPositionAuthority>().InstancePerDependency();
        builder.RegisterType<PartyMovementTracer>().As<IPartyMovementTracer>().SingleInstance();
        builder.RegisterType<AlleyGarrisonData>().As<IAlleyGarrisonData>().InstancePerDependency();
        builder.RegisterType<AlleyFightOwnerTracker>().As<IAlleyFightOwnerTracker>().SingleInstance();
        builder.RegisterModule<IssuesModule>();
#if DEBUG
        builder.RegisterType<ClanLordMovementFixture>().As<IClanLordMovementFixture>().SingleInstance();
        builder.RegisterType<ClanLordMovementFixtureRules>().As<IClanLordMovementFixtureRules>().InstancePerDependency();
#endif
        builder.RegisterType<PartyAiBatchRunner>().As<IPartyAiBatchRunner>().SingleInstance().AutoActivate();
        builder.RegisterType<BarterClientPresentation>().As<IBarterClientPresentation>().InstancePerDependency();
        builder.RegisterType<SafePassagePartyResolver>().AsSelf().As<ISafePassagePartyResolver>().InstancePerDependency();
        builder.RegisterType<PrisonerCustody>().As<IPrisonerCustody>().InstancePerDependency();
        builder.RegisterType<BarterConversationContextResolver>().As<IBarterConversationContextResolver>().InstancePerDependency();
        builder.RegisterType<PeacePursuitCleaner>().As<IPeacePursuitCleaner>().InstancePerDependency();
        builder.RegisterType<PartyVisibilitySweep>().As<IPartyVisibilitySweep>().InstancePerDependency();
        builder.RegisterType<ConversationRestartContextTracker>().As<IConversationRestartContextTracker>().SingleInstance();
        builder.RegisterType<BattleReturnTracker>().As<IBattleReturnTracker>().SingleInstance();
        builder.RegisterType<BattleHostRegistry>().As<IBattleHostRegistry>().SingleInstance();
        builder.RegisterType<BattleHostRetentionPolicy>().As<IBattleHostRetentionPolicy>().InstancePerDependency();
        // The handler keeps which map events it finalized, so the service is that same instance.
        builder.Register(context => context.Resolve<BattleFinalizeHandler>()).As<IServerMapEventFinalizer>();
        if (ModInformation.IsNavalEnabled)
        {
            builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(GameInterface).Assembly, GameInterface.HARMONY_NAVAL_CATEGORY));
            foreach (var registry in NavalOnlyTypes.Where(RegistryModule.IsAutoRegistry))
                builder.RegisterType(registry).AsSelf().SingleInstance().AutoActivate();
            builder.RegisterType<BattleShipFateLedger>().As<IBattleShipFateLedger>().SingleInstance();
            builder.RegisterType<NavalNpcFleetAttemptTracker>().As<INavalNpcFleetAttemptTracker>().SingleInstance();
            builder.RegisterType<BattleShipFateApplier>().As<IBattleShipFateApplier>().InstancePerDependency();
        }
        // Stays registered while naval is off: MapEventResultsInterface, shared with land battles, takes it.
        builder.RegisterType<LootShipHold>().As<ILootShipHold>().SingleInstance();
        builder.RegisterType<LocationFightRegistry>().As<ILocationFightRegistry>().InstancePerLifetimeScope();
        builder.RegisterType<LocationHostRegistry>().As<ILocationHostRegistry>().SingleInstance();
        builder.RegisterType<LocationConversationAgentGuard>().As<ILocationConversationAgentGuard>().InstancePerDependency();
        builder.RegisterType<BattleAgentBudget>().As<IBattleAgentBudget>().InstancePerDependency();
        builder.RegisterType<NearbyPartyReinforcer>().As<INearbyPartyReinforcer>().InstancePerDependency();
#if DEBUG
        // One capture spans the independently resolved DEBUG commands for this campaign session.
        builder.RegisterType<DefenderFixtureBehaviorIdentity>().As<IDefenderFixtureBehaviorIdentity>().InstancePerDependency();
        builder.RegisterType<DefenderSiegeContextFixture>().As<IDefenderSiegeContextFixture>().SingleInstance();
        builder.RegisterType<DefenderFixtureCaptivityActions>().As<IDefenderFixtureCaptivityActions>().InstancePerDependency();
        if (ModInformation.IsNavalEnabled)
        {
            builder.RegisterType<NavalScenarioState>().As<INavalScenarioState>().SingleInstance();
            builder.RegisterType<NavalScenarioResolver>().As<INavalScenarioResolver>().InstancePerDependency();
            builder.RegisterType<NavalScenarioStager>().As<INavalScenarioStager>().InstancePerDependency();
            builder.RegisterType<NavalBattleStaging>().As<INavalBattleStaging>().InstancePerDependency();
            builder.RegisterType<NavalEngageResetTracer>().As<INavalEngageResetTracer>().SingleInstance();
        }
#endif
        builder.RegisterType<SiegeMapEventLeaderReconciler>().As<ISiegeMapEventLeaderReconciler>().InstancePerDependency();
        builder.RegisterType<AiSiegeAssaultReadiness>().As<IAiSiegeAssaultReadiness>().InstancePerDependency();
        builder.RegisterType<SiegeDefenderCommandAuthority>().As<ISiegeDefenderCommandAuthority>().InstancePerDependency();
        builder.RegisterType<AiSiegeTerminalPolicy>().As<IAiSiegeTerminalPolicy>().SingleInstance();
        builder.RegisterType<SiegeFinalizeTracker>().As<ISiegeFinalizeTracker>().InstancePerLifetimeScope();
        builder.RegisterType<ClientForceActionDenialTracker>().As<IClientForceActionDenialTracker>().InstancePerLifetimeScope();
        builder.RegisterType<ClientDeferredForceTransferScreenTracker>().As<IClientDeferredForceTransferScreenTracker>().InstancePerLifetimeScope();
        builder.RegisterType<ClientVillageHostileActionTracker>().As<IClientVillageHostileActionTracker>().InstancePerLifetimeScope();
        builder.RegisterType<SiegeEventGraphSynchronizer>().As<ISiegeEventGraphSynchronizer>().InstancePerDependency();
        builder.RegisterType<MapEventContributionBarrier>().As<IMapEventContributionBarrier>().InstancePerDependency();
        builder.RegisterType<SiegeBreakOut>().As<ISiegeBreakOut>().InstancePerDependency();
        builder.RegisterType<ArmyDisbander>().As<IArmyDisbander>().InstancePerDependency();
        builder.RegisterType<ArmyLeaver>().As<IArmyLeaver>().InstancePerDependency();
        builder.RegisterType<PlayerSiegeTargetScoring>().As<IPlayerSiegeTargetScoring>().InstancePerDependency();
        builder.RegisterType<ArmyFormationPositionConvergence>().As<IArmyFormationPositionConvergence>().InstancePerDependency();
        builder.RegisterType<MapEventLoadCleaner>().As<IMapEventLoadCleaner>().InstancePerDependency();
        // Shared so the per tick Update patch reads it from the provider cache.
        builder.RegisterType<StalledMapEventResolver>().As<IStalledMapEventResolver>().InstancePerLifetimeScope();
        builder.RegisterType<BattlePeaceTracker>().As<IBattlePeaceTracker>().InstancePerLifetimeScope();
        // Scoped so the barter patches and the trade handler share one trade and one pending offer per client.
        builder.RegisterType<PlayerPartyTradeContext>().As<IPlayerPartyTradeContext>().InstancePerLifetimeScope();
        builder.RegisterType<PlayerPartyTradeSender>().As<IPlayerPartyTradeSender>().InstancePerLifetimeScope();
        builder.RegisterType<PlayerPartyTradeOverlayInterface>().As<IPlayerPartyTradeOverlayInterface>().InstancePerDependency();
        builder.RegisterType<PlayerPartyTradeKeyResolver>().As<IPlayerPartyTradeKeyResolver>().InstancePerDependency();
        builder.RegisterType<PlayerPartyTradeOfferBuilder>().As<IPlayerPartyTradeOfferBuilder>().InstancePerDependency();
        builder.RegisterType<PlayerPartyTradeOfferResolver>().As<IPlayerPartyTradeOfferResolver>().InstancePerDependency();
        builder.RegisterType<LeaderlessClanResolver>().As<ILeaderlessClanResolver>().InstancePerDependency();
        builder.RegisterType<EmptyLordPartyResetter>().As<IEmptyLordPartyResetter>().InstancePerDependency();
        builder.RegisterType<BattleRewardLoadRepairer>().As<IBattleRewardLoadRepairer>().InstancePerDependency();
        builder.RegisterType<EncounterMenuConditionRefresher>().As<IEncounterMenuConditionRefresher>().InstancePerDependency();
        builder.RegisterType<MenuOptionsRefresher>().As<IMenuOptionsRefresher>().InstancePerDependency();
        builder.RegisterType<PartyScreenRosterRefresher>().As<IPartyScreenRosterRefresher>().InstancePerDependency();
        builder.RegisterType<PartyScreenLockPreserver>().As<IPartyScreenLockPreserver>().InstancePerDependency();
        builder.RegisterType<PlayerTroopXpRelevance>().As<IPlayerTroopXpRelevance>().InstancePerDependency();
        builder.RegisterType<PrisonerSaleValidator>().As<IPrisonerSaleValidator>().InstancePerDependency();
        builder.RegisterType<PlayerRansomReleaseSettlementProvider>().As<IPlayerRansomReleaseSettlementProvider>().InstancePerDependency();
        builder.RegisterType<SessionHeroMeetingDataInterface>().As<ISessionHeroMeetingDataInterface>().InstancePerDependency();
        builder.RegisterType<PrisonerSaleProcessor>().As<IPrisonerSaleProcessor>().InstancePerDependency();
        builder.RegisterType<PartyScreenRosterBaselineProvider>().As<IPartyScreenRosterBaselineProvider>().InstancePerDependency();
        builder.RegisterType<BanditPartyHomeSettlementRepairer>().As<IBanditPartyHomeSettlementRepairer>().InstancePerDependency();
        builder.RegisterType<DeadHeroCaptivityRepairer>().As<IDeadHeroCaptivityRepairer>().InstancePerDependency();
        builder.RegisterType<WorkshopRepairer>().As<IWorkshopRepairer>().InstancePerDependency();
        builder.RegisterType<BloodFeudRepairer>().As<IBloodFeudRepairer>().InstancePerDependency();
        builder.RegisterType<PlayerCharacterLoadRepairer>().As<IPlayerCharacterLoadRepairer>().InstancePerDependency();
        builder.RegisterType<CultureDefaultPolicyRepairer>().As<ICultureDefaultPolicyRepairer>().InstancePerDependency();
        builder.RegisterType<MapEventLogger>().As<IMapEventLogger>().SingleInstance();
        builder.RegisterType<TroopRosterLogger>().As<ITroopRosterLogger>().SingleInstance();
        builder.RegisterType<PartySyncPerformanceClock>().As<IPartySyncPerformanceClock>().SingleInstance();
        builder.RegisterType<PartySyncPerformanceFileWriter>().As<IPartySyncPerformanceFileWriter>().SingleInstance();
        builder.RegisterType<PartySyncPerformancePartyProvider>().As<IPartySyncPerformancePartyProvider>().SingleInstance();
        builder.RegisterType<LiveTestCommandDispatcher>().As<ILiveTestCommandDispatcher>().InstancePerDependency();
        builder.RegisterType<CoopModulePathResolver>().As<ICoopModulePathResolver>().InstancePerDependency();
        builder.RegisterType<FixedTownNpcService>().AsSelf().SingleInstance();
        builder.RegisterType<LocationMissionCharacters>().As<ILocationMissionCharacters>().SingleInstance();
        builder.RegisterType<LocationNpcAuthorityState>().As<ILocationNpcAuthorityState>().SingleInstance();
        builder.RegisterType<LocationConversationClientState>()
            .As<ILocationConversationClientState>()
            .SingleInstance();
        builder.RegisterType<SettlementHeroSpawnPool>()
            .As<ISettlementHeroSpawnPool>()
            .InstancePerDependency();
        builder.RegisterType<KingdomCreationSettlementTracker>().AsSelf().As<IKingdomCreationSettlementTracker>().SingleInstance();
        builder.RegisterType<KingdomCreator>().AsSelf().As<IKingdomCreator>().SingleInstance();
        builder.RegisterType<KingdomDecisionOutcomeResolver>().AsSelf().As<IKingdomDecisionOutcomeResolver>().SingleInstance();
        builder.RegisterType<KingdomDecisionOutcomeOrder>().AsSelf().As<IKingdomDecisionOutcomeOrder>().InstancePerDependency();
        builder.RegisterType<KingdomDecisionRoundPresentation>().AsSelf().As<IKingdomDecisionRoundPresentation>().InstancePerDependency();
        builder.RegisterType<SettlementDecisionResultPresentation>().AsSelf().As<ISettlementDecisionResultPresentation>().SingleInstance();
        builder.RegisterType<KingdomDecisionVoteManager>().AsSelf().As<IKingdomDecisionVoteManager>().SingleInstance();
        builder.RegisterType<KingdomMembershipState>().AsSelf().As<IKingdomMembershipState>().SingleInstance();
        builder.RegisterType<OfflineFactionProtection>().As<IOfflineFactionProtection>().InstancePerDependency();
        // Scoped so the election's redirect and the AddDecision gate share one scope.
        builder.RegisterType<RedirectedOfferProposerScope>().As<IRedirectedOfferProposerScope>().InstancePerLifetimeScope();
        // Single instance so the hot AI targeting patch resolves it from the container's cache.
        builder.RegisterType<OfflineSiegeAndRaidProtection>().As<IOfflineSiegeAndRaidProtection>().SingleInstance();
        builder.RegisterType<ClientClanStrengthRefresher>().As<IClientClanStrengthRefresher>().InstancePerDependency();
        builder.RegisterType<MainPartyBattleRewardsCache>().As<IMainPartyBattleRewardsCache>().SingleInstance();
        builder.RegisterType<PlayerEncounterCleanup>().As<IPlayerEncounterCleanup>().InstancePerDependency();
        builder.RegisterType<HideoutEncounterHold>().As<IHideoutEncounterHold>().InstancePerDependency();
        builder.RegisterType<PacketManager>().As<IPacketManager>().SingleInstance();
        builder.RegisterType<MapEventInitializationBarrierBinding>().SingleInstance().AutoActivate();
        builder.RegisterType<BattleTroopResolver>().As<IBattleTroopResolver>().InstancePerDependency();
        builder.RegisterType<RetreatedMapEventPartyTracker>().As<IRetreatedMapEventPartyTracker>().SingleInstance();

#if DEBUG
        builder.RegisterModule<global::GameInterface.Services.LiveTesting.LiveTestUiModule>();
#endif
        builder.RegisterModule<ServiceModule>();
        builder.RegisterModule<ObjectManagerModule>();
        builder.RegisterModule<RegistryModule>();
        builder.RegisterModule<AutoSyncModule>();

        base.Load(builder);
    }

    // Whether a scanned type is registered: everything, except NavalOnlyTypes while NavalDLC co-op is off.
    internal static bool ShouldRegister(Type type) =>
        ModInformation.IsNavalEnabled || !NavalOnlyTypes.Contains(type);

    // Log injector
    protected override void AttachToComponentRegistration(IComponentRegistryBuilder componentRegistry, IComponentRegistration registration)
    {
        registration.PipelineBuilding += (sender, pipeline) =>
        {
            pipeline.Use(PipelinePhase.Activation, MiddlewareInsertionMode.StartOfPhase, (c, next) =>
            {
                var forType = c.Registration.Activator.LimitType;

                var logParameter = new ResolvedParameter(
                    (p, c) => p.ParameterType == typeof(ILogger),
                    (p, c) => AccessTools.Method(typeof(LogManager), nameof(LogManager.GetLogger)).MakeGenericMethod(forType).Invoke(null, null) as ILogger);

                c.GetType().Property(nameof(c.Parameters)).SetValue(c, c.Parameters.Union(new[] { logParameter }));

                next(c);
            });
        };
    }
}
