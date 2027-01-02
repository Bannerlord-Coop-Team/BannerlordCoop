using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;
using Quest = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Run the real issue constructor with different local reservations and route each rescue ending.</summary>
public class ProdigalSonTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string townId;
    private readonly string firstId;
    private readonly string houseId;
    private readonly string sonId;
    private readonly string leaderId;

    public ProdigalSonTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        townId = environment.CreateRegisteredObject<Settlement>();
        firstId = environment.CreateRegisteredObject<Location>();
        houseId = environment.CreateRegisteredObject<Location>();
        sonId = environment.CreateRegisteredObject<Hero>();
        leaderId = environment.CreateRegisteredObject<Hero>();

        byte[] captured = null!;
        scenario = new QuestScenario(environment, (EnvironmentInstance instance, Hero giver) =>
        {
            // Vanilla builds the gang leader's encyclopedia link when it names the house.
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();

            var town = instance.GetRegisteredObject<Settlement>(townId);
            var first = instance.GetRegisteredObject<Location>(firstId);
            var house = instance.GetRegisteredObject<Location>(houseId);
            first.CanBeReserved = house.CanBeReserved = true;
            town.LocationComplex = new LocationComplex();
            town.LocationComplex._locations.Add("house_1", first);
            town.LocationComplex._locations.Add("house_2", house);
            var leader = instance.GetRegisteredObject<Hero>(leaderId);
            leader.StayingInSettlement = town;

            Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
            var strategy = descriptor.CreationCaptureStrategy;
            if (instance != environment.Server) return strategy.CreateIssue(giver, captured);

            first.ReserveLocation(new TextObject("Occupied"), new TextObject("Occupied"));
            var offer = new Issue(giver, instance.GetRegisteredObject<Hero>(sonId), leader);
            captured = strategy.Capture(offer);
            return offer;
        });
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void EmptyHouseOpensForTheObserverOnlyWhileThePersonalRescueIsTaken()
    {
        var observer = scenario.ClientB;
        observer.Call(() =>
        {
            var issue = (Issue)observer.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
            var house = observer.GetRegisteredObject<Location>(houseId);
            var town = observer.GetRegisteredObject<Settlement>(townId);
            Assert.Same(house, issue._targetHouse);
            Assert.True(house.IsReserved);
            Assert.False(observer.GetRegisteredObject<Location>(firstId).IsReserved);
            Assert.Same(observer.GetRegisteredObject<Hero>(sonId), issue._prodigalSon);
            Assert.Same(observer.GetRegisteredObject<Hero>(leaderId), issue._targetHero);

            var access = new DefaultSettlementAccessModel();
            Assert.False(access.CanMainHeroAccessLocation(town, "house_2", out _, out _));
            issue._issueState = IssueBase.IssueState.SolvingWithAlternativeSolution;
            Assert.False(access.CanMainHeroAccessLocation(town, "house_2", out _, out _));
            issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            Assert.Null(issue.IssueQuest);
            Assert.True(access.CanMainHeroAccessLocation(town, "house_2", out _, out _));

            using (new AllowedThread()) issue.IssueFinalized();
            Assert.False(house.IsReserved);
            Assert.False(access.CanMainHeroAccessLocation(town, "house_2", out _, out _));
        });
    }

    private void StartRescue()
    {
        using var dialogs = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)));
        var server = scenario.Server;
        var client = scenario.ClientA;
        foreach (var instance in new[] { server, client, scenario.ClientB })
        {
            instance.Call(() =>
            {
                using var allowed = new AllowedThread();
                var issue = (Issue)instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue;
                issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                    scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
                if (instance == scenario.ClientB) return;
                issue.IssueQuest = new Quest("rescue", issue.IssueOwner, issue._targetHero,
                    issue._prodigalSon, issue._targetHouse, 0.5f, CampaignTime.Never, 1000);
                issue.IsTriedToSolveBefore = true;
                if (instance == client) issue.IssueQuest.StartQuest();
            });
        }
    }

    [Theory]
    [InlineData(true, IssueOutcome.QuestFail)]
    [InlineData(false, IssueOutcome.QuestCancel)]
    public void HostilityFailsTheRescueOnlyWhenTheOwnerStartedTheWar(bool ownerStartedWar, IssueOutcome expected)
    {
        StartRescue();
        var server = scenario.Server;
        server.Call(() =>
        {
            var giver = server.GetRegisteredObject<Hero>(scenario.NotableId);
            var owner = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var actor = ownerStartedWar ? owner : server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            using (new AllowedThread())
            {
                owner.Clan.Id = new MBGUID(1);
                giver.Clan.Id = new MBGUID(2);
                if (actor != owner) actor.Clan = owner.Clan;
            }
            VillageHostileFactionStanceHelper.ApplyWarStance(owner.MapFaction, giver.MapFaction);
            using var scope = new MainHeroSubstitutionScope(actor, actor.PartyBelongedTo);
            CampaignEventDispatcher.Instance.OnWarDeclared(actor.MapFaction, giver.MapFaction,
                DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility);
        });
        Assert.Equal(expected, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(nameof(Quest.FinishQuestSuccess1), IssueOutcome.QuestSuccess, "axLR9bQo")]
    [InlineData(nameof(Quest.FinishQuestSuccess3), IssueOutcome.QuestSuccess, "Rb7g1U2s")]
    [InlineData(nameof(Quest.FinishQuestFail2), IssueOutcome.QuestFail, "d5a8xQos")]
    public void RescueEndsWithTheChosenOutcomeAndPaysOnlyForSuccess(string ending, IssueOutcome outcome, string logId)
    {
        StartRescue();
        var server = scenario.Server;
        var client = scenario.ClientA;
        var ownerQuest = (Quest)scenario.QuestOf(client);
        var mirror = (Quest)scenario.QuestOf(server);
        var gold = 0;
        server.Call(() => gold = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
        using var effects = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)),
            AccessTools.Method(typeof(ChangeRelationAction), nameof(ChangeRelationAction.ApplyPlayerRelation)));

        client.Call(() =>
        {
            switch (ending)
            {
                case nameof(Quest.FinishQuestSuccess1): ownerQuest.FinishQuestSuccess1(); break;
                case nameof(Quest.FinishQuestSuccess3): ownerQuest.FinishQuestSuccess3(); break;
                case nameof(Quest.FinishQuestFail2): ownerQuest.FinishQuestFail2(); break;
            }
        });

        Assert.Equal(outcome, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        server.Call(() =>
        {
            // Freeing the son and persuading the leader pay the same gold but write different logs.
            Assert.Equal(logId, mirror.JournalEntries.Last().LogText.GetID());
            var reward = outcome == IssueOutcome.QuestSuccess ? ownerQuest.RewardGold : 0;
            Assert.Equal(gold + reward, server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
        });
    }

    [Fact]
    public void StalePaymentIsRefusedAndRetryPaysTheLeaderAndRewardsTheOwner()
    {
        StartRescue();
        var server = scenario.Server;
        var client = scenario.ClientA;
        using var effects = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)),
            AccessTools.Method(typeof(ChangeRelationAction), nameof(ChangeRelationAction.ApplyPlayerRelation)));
        var ownerQuest = (Quest)scenario.QuestOf(client);
        var debt = ownerQuest.DebtWithInterest;
        var leaderGold = 0;
        server.Call(() =>
        {
            using var allowed = new AllowedThread();
            var owner = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            owner.ChangeHeroGold(debt - 1 - owner.Gold);
            leaderGold = server.GetRegisteredObject<Hero>(leaderId).Gold;
        });

        client.Call(() => ownerQuest.FinishQuestSuccess4());
        Assert.Single(client.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Empty(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.Empty(effects.CallsFor(server));
        server.Call(() =>
        {
            var owner = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            Assert.Equal(debt - 1, owner.Gold);
            Assert.Equal(leaderGold, server.GetRegisteredObject<Hero>(leaderId).Gold);
            using (new AllowedThread()) owner.ChangeHeroGold(1);
        });

        client.Call(() => ownerQuest.FinishQuestSuccess4());
        Assert.Equal(IssueOutcome.QuestSuccess,
            Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(new[] { nameof(GainRenownAction.ApplyInternal), nameof(ChangeRelationAction.ApplyPlayerRelation) },
            effects.CallsFor(server));
        server.Call(() =>
        {
            Assert.Equal(leaderGold + debt, server.GetRegisteredObject<Hero>(leaderId).Gold);
            Assert.Equal(ownerQuest.RewardGold, server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
            Assert.Equal(Hero.CharacterStates.Released, server.GetRegisteredObject<Hero>(sonId).HeroState);
            Assert.True(server.GetRegisteredObject<Location>(firstId).IsReserved);
        });
        Assert.True(ownerQuest.IsFinalized);
        foreach (var instance in new[] { server, client, scenario.ClientB })
            instance.Call(() => Assert.False(instance.GetRegisteredObject<Location>(houseId).IsReserved));
    }
}
