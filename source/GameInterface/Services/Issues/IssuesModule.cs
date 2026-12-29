using Autofac;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Conversation;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Gating;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Framework.Resolvers;
using GameInterface.Services.Issues.Quests.CaravanAmbush;
using GameInterface.Services.Issues.Quests.ArtisanProducts;
using GameInterface.Services.Issues.Quests.ArtOfTrade;
using GameInterface.Services.Issues.Quests.LadysKnightOut;
using GameInterface.Services.Issues.Quests.HeadmanNeedsToDeliverAHerd;
using GameInterface.Services.Issues.Quests.LandLordCompanyOfTrouble;
using GameInterface.Services.Issues.Quests.LandlordNeedsAccessToVillageCommons;
using GameInterface.Services.Issues.Quests.MerchantNeedsHelpWithOutlaws;
using GameInterface.Services.Issues.Quests.RaidAnEnemyTerritory;
using GameInterface.Services.Issues.Quests.LesserNobleRevolt;
using GameInterface.Services.Issues.Quests.SnareTheWealthy;
using GameInterface.Services.Issues.Quests.TheConquestOfSettlement;
using GameInterface.Services.Issues.Quests.GangLeaderNeedsToOffloadStolenGoods;
using GameInterface.Services.Issues.Quests.VillageNeedsTools;
using System;
using GameInterface.Services.Issues.Quests.RevenueFarming;
using GameInterface.Services.Issues.Quests.EscortMerchantCaravan;
using GameInterface.Services.Issues.Quests.ExtortionByDeserters;
using GameInterface.Services.Issues.Quests.LordsNeedsTutor;
using GameInterface.Services.Issues.Framework.Visibility;

namespace GameInterface.Services.Issues;

/// <summary>
/// Dependancy injection registration for issues & quests
/// </summary>
internal class IssuesModule : Module
{
    private const string QuestsNamespace = "GameInterface.Services.Issues.Quests";

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<QuestFeatureFlag>().As<IQuestFeatureFlag>().InstancePerDependency();
        builder.RegisterType<QuestTypeRegistry>().As<IQuestTypeRegistry>().SingleInstance();
        builder.RegisterType<IssueResolver>().As<IIssueResolver>().SingleInstance();
        builder.RegisterType<IssueOwnerResolver>().As<IIssueOwnerResolver>().SingleInstance();
        builder.RegisterType<IssueJournalPeerCache>().As<IIssueJournalPeerCache>().InstancePerLifetimeScope();
        builder.RegisterType<IssueOwnershipRegistry>().As<IIssueOwnershipRegistry>().SingleInstance();
        builder.RegisterType<IssueEndingClaimRegistry>().As<IIssueEndingClaimRegistry>().SingleInstance();
        builder.RegisterType<IssueEndingCoordinator>().As<IIssueEndingCoordinator>().SingleInstance();
        builder.RegisterType<AlternativeSolutionTroopValidator>().As<IAlternativeSolutionTroopValidator>().InstancePerDependency();
        builder.Register(context => context.Resolve<QuestPartyCleanup>()).As<IQuestPartyCleanup>();
        builder.Register(context => context.Resolve<AlternativeSolutionCommitments>()).As<IAlternativeSolutionCommitments>();
        builder.Register(context => context.Resolve<AlternativeSolutionPicker>()).As<IAlternativeSolutionPicker>();
        builder.RegisterType<IssueAcceptPreconditions>().As<IIssueAcceptPreconditions>().InstancePerDependency();
        builder.RegisterType<ArtisanProductsProgress>().As<IArtisanProductsProgress>().InstancePerDependency();
        builder.RegisterType<ArtOfTradeLoanTracker>().As<IArtOfTradeLoanTracker>().InstancePerLifetimeScope();
        builder.RegisterType<OutcomeDispatcher>().As<IOutcomeDispatcher>().SingleInstance();
        builder.RegisterType<IssueMissionVisibility>().As<IIssueMissionVisibility>().InstancePerDependency();
        builder.RegisterType<ClientIssueDailyTickService>()
            .As<IClientIssueDailyTickService>()
            .InstancePerDependency();
        builder.Register(context => context.Resolve<CaravanAmbushRewardConversation>()).As<ICaravanAmbushRewardConversation>();
        builder.RegisterType<CaravanAmbushMapConversation>().As<ICaravanAmbushMapConversation>().InstancePerDependency();
        builder.RegisterType<CaravanAmbushProgress>().As<ICaravanAmbushProgress>().InstancePerLifetimeScope();
        builder.RegisterType<CaravanAmbushWorldEventService>().As<ICaravanAmbushWorldEventService>().InstancePerLifetimeScope();
        builder.RegisterType<VillageCommonsParties>().As<IVillageCommonsParties>().InstancePerDependency();
        builder.Register(context => context.Resolve<VillageCommonsWorldEventService>()).As<IVillageCommonsWorldEventService>();
        builder.RegisterType<SnareTheWealthyWorldEventService>().As<ISnareTheWealthyWorldEventService>().InstancePerDependency();
        builder.Register(context => context.Resolve<SnareTheWealthyBattleService>()).As<ISnareTheWealthyBattleService>();
        builder.RegisterType<HeadmanHerdCleanup>().As<IHeadmanHerdCleanup>().SingleInstance();
        builder.RegisterType<IssueCancellationCoordinator>().As<IIssueCancellationCoordinator>().InstancePerLifetimeScope();
        builder.RegisterType<IssueConversationTracker>().As<IIssueConversationTracker>().SingleInstance();
        builder.RegisterType<IssueConversationGuard>().As<IIssueConversationGuard>().SingleInstance();
        builder.RegisterType<MerchantOutlawsProgress>().As<IMerchantOutlawsProgress>().InstancePerLifetimeScope();
        builder.RegisterType<RaidAnEnemyTerritoryProgress>().As<IRaidAnEnemyTerritoryProgress>().InstancePerDependency();
        builder.RegisterType<ExtortionByDesertersProgress>().As<IExtortionByDesertersProgress>().InstancePerLifetimeScope();
        builder.RegisterType<ExtortionByDesertersWorldEventService>().As<IExtortionByDesertersWorldEventService>().InstancePerLifetimeScope();
        builder.RegisterType<MerchantOutlawsHourlyTick>().As<IMerchantOutlawsHourlyTick>().InstancePerDependency();
        builder.Register(context => context.Resolve<LordSolutionCoordinator>()).As<ILordSolutionCoordinator>();
        builder.Register(context => context.Resolve<FinalizationCoordinator>()).As<IIssueFinalizationReplay>();
        builder.Register(context => context.Resolve<QuestSolutionAcceptCoordinator>()).As<IQuestSolutionAcceptCoordinator>();
        builder.Register(context => context.Resolve<GangLeaderDealHandler>()).As<IGangLeaderDealHandler>();
        builder.Register(context => context.Resolve<GangLeaderHideoutBattleService>()).As<IGangLeaderHideoutBattleService>();
        builder.RegisterType<TheConquestOfSettlementService>()
            .As<ITheConquestOfSettlementService>()
            .SingleInstance();
        builder.RegisterType<LesserNobleRevoltWorldEventService>()
            .As<ILesserNobleRevoltWorldEventService>()
            .SingleInstance();
        builder.RegisterType<LandLordCompanyOfTroubleService>()
            .As<ILandLordCompanyOfTroubleService>()
            .InstancePerDependency();
        builder.RegisterType<LandLordCompanyOfTroubleMercenaries>()
            .As<ILandLordCompanyOfTroubleMercenaries>()
            .InstancePerDependency();
        builder.RegisterType<EscortProgress>().As<IEscortProgress>().InstancePerDependency();
        builder.RegisterType<QuestEventRelay>().As<IQuestEventRelay>().InstancePerDependency();
        builder.RegisterType<VillageNeedsToolsService>().As<IVillageNeedsToolsService>().InstancePerDependency();
        builder.RegisterType<LadysKnightOutTournamentProgress>().As<ILadysKnightOutTournamentProgress>().InstancePerLifetimeScope();
        builder.RegisterType<LordsNeedsTutorService>().As<ILordsNeedsTutorService>().InstancePerDependency();
        builder.RegisterType<LordsNeedsTutorProgress>().As<ILordsNeedsTutorProgress>().InstancePerDependency();
        builder.RegisterType<TutorFarewellConversation>().As<ITutorFarewellConversation>().InstancePerDependency();
        builder.RegisterType<IssueDismisser>().As<IIssueDismisser>().InstancePerDependency();
        builder.RegisterType<IssueJournalCloser>().As<IIssueJournalCloser>().InstancePerDependency();
        builder.RegisterType<OwnerQuestJournalReplayer>().As<IOwnerQuestJournalReplayer>().InstancePerDependency();
        builder.RegisterType<TextObjectComparer>().As<ITextObjectComparer>().InstancePerDependency();

        builder.RegisterAssemblyTypes(typeof(IssuesModule).Assembly)
            .Where(IsQuestPiece)
            .AsSelf()
            .AsImplementedInterfaces()
            .SingleInstance();

        builder.RegisterType<RevenueFarmingSessionStore>().As<IRevenueFarmingSessionStore>().InstancePerLifetimeScope();
        builder.RegisterType<RevenueFarmingExecutionScope>().As<IRevenueFarmingExecutionScope>().InstancePerLifetimeScope();
        builder.RegisterType<RevenueFarmingActions>().As<IRevenueFarmingActions>().InstancePerDependency();

        base.Load(builder);
    }

    private static bool IsQuestPiece(Type type)
    {
        if (!type.IsClass || type.IsAbstract || type.Namespace == null || !type.Namespace.StartsWith(QuestsNamespace))
        {
            return false;
        }

        return typeof(IQuestTypeDescriptor).IsAssignableFrom(type)
            || typeof(ICreationCaptureStrategy).IsAssignableFrom(type)
            || typeof(IQuestSolutionAcceptStrategy).IsAssignableFrom(type)
            || typeof(IAlternativeSolutionAcceptStrategy).IsAssignableFrom(type)
            || typeof(IFinalizationProofStrategy).IsAssignableFrom(type)
            || typeof(ITroopReturnStrategy).IsAssignableFrom(type);
    }
}
