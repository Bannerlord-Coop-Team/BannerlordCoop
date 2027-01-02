using Coop.Api.Messaging;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Issues.Quests.FamilyFeud;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Tests.Services.Issues;
using HarmonyLib;
using Helpers;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Issue = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssue;
using Quest = SandBox.Issues.FamilyFeudIssueBehavior.FamilyFeudIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Follow the culprit through pickup, mission results and issue-first dismissal.</summary>
public sealed class FamilyFeudTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string notableId;
    private readonly string villageId;
    private readonly string counterId;
    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(scenario.Server);

    public FamilyFeudTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        notableId = environment.CreateRegisteredObject<Hero>();
        villageId = environment.CreateRegisteredObject<Settlement>();
        counterId = environment.CreateRegisteredObject<Hero>();
        byte[] captured = null!;
        scenario = new QuestScenario(environment, (EnvironmentInstance instance, Hero giver) =>
        {
            Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGet(typeof(Issue), out var descriptor));
            var strategy = descriptor.CreationCaptureStrategy;
            if (instance == environment.Server)
            {
                var issue = new Issue(giver, instance.GetRegisteredObject<Hero>(notableId),
                    instance.GetRegisteredObject<Settlement>(villageId))
                {
                    CounterOfferHero = instance.GetRegisteredObject<Hero>(counterId)
                };
                captured = strategy.Capture(issue);
                return issue;
            }

            var mirror = (Issue)strategy.CreateIssue(giver, captured);
            strategy.ApplyAfterCreation(mirror, captured);
            return mirror;
        });
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void TheServerChoosesBothNotablesAndTheVillage()
    {
        foreach (var client in environment.Clients)
        {
            client.Call(() =>
            {
                var issue = Assert.IsType<Issue>(client.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
                Assert.Same(client.GetRegisteredObject<Hero>(notableId), issue._targetNotable);
                Assert.Same(client.GetRegisteredObject<Settlement>(villageId), issue._targetVillage);
                Assert.Same(client.GetRegisteredObject<Hero>(counterId), issue.CounterOfferHero);
            });
        }
    }

    [Fact]
    public void OnlyTheOwnerCanReserveTheCulpritUntilPickup()
    {
        var server = scenario.Server;
        var culpritId = environment.CreateRegisteredObject<Hero>();
        var quest = (Quest)scenario.AttachQuest(server, giver =>
        {
            var feud = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            feud.QuestGiver = giver;
            feud._culprit = server.GetRegisteredObject<Hero>(culpritId);
            feud._culprit.Occupation = Occupation.Wanderer;
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            return feud;
        });

        string CharacterId(string heroId)
        {
            var character = server.GetRegisteredObject<Hero>(heroId).CharacterObject;
            if (!server.ObjectManager.TryGetId(character, out var id))
                Assert.True(server.ObjectManager.AddExisting(id = heroId + "_character", character));
            return id;
        }

        string target = null!;
        server.Call(() =>
        {
            Assert.True(server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            target = CharacterId(culpritId);
            // QuestScenario leaves the players' location character ids blank.
            foreach (var player in new[] { scenario.PlayerA, scenario.PlayerB })
                Assert.True(server.Resolve<IPlayerManager>().ReplacePlayer(player, new Player(
                    player.ControllerId, player.HeroId, player.MobilePartyId, player.ClanId, CharacterId(player.HeroId))));
        });

        server.SimulateMessage(scenario.ClientB.NetPeer, new NetworkRequestLocationConversation("village_center", target, 1));
        server.SimulateMessage(scenario.ClientA.NetPeer, new NetworkRequestLocationConversation("village_center", target, 2));
        Assert.Equal(1, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkLocationConversationDenied>()).Generation);
        Assert.Equal(2, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkAllowLocationConversation>()).Generation);
        server.SimulateMessage(scenario.ClientA.NetPeer, new NetworkLocationConversationEnded());

        server.Call(() => quest._culpritJoinedPlayerParty = true);
        server.NetworkSentMessages.Clear();
        server.SimulateMessage(scenario.ClientB.NetPeer, new NetworkRequestLocationConversation("village_center", target, 3));
        Assert.Equal(3, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkAllowLocationConversation>()).Generation);
    }

    private (string CulpritId, string TownId) SetUpFeud(bool joined)
    {
        var owner = scenario.ClientA;
        var culpritId = environment.CreateRegisteredObject<Hero>();
        var townId = environment.CreateRegisteredObject<Town>();
        var boundId = environment.CreateRegisteredObject<Settlement>();
        var giverVillageId = environment.CreateRegisteredObject<Village>();
        var settlementId = environment.CreateRegisteredObject<Settlement>();
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using var allowed = new AllowedThread();
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var town = instance.GetRegisteredObject<Town>(townId);
                var bound = instance.GetRegisteredObject<Settlement>(boundId);
                bound.SetSettlementComponent(town);
                town.Security = 50f;
                town.Prosperity = 1000f;
                var village = instance.GetRegisteredObject<Village>(giverVillageId);
                var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
                settlement.SetSettlementComponent(village);
                village.Bound = bound;
                giver.StayingInSettlement = settlement;
                giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
                Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                    scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
                var player = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
                player.Clan.SetLeader(player);
                var culprit = instance.GetRegisteredObject<Hero>(culpritId);
                culprit.Occupation = Occupation.Wanderer;
                culprit.Clan = null;
                if (joined)
                {
                    culprit.CompanionOf = player.Clan;
                    player.PartyBelongedTo.MemberRoster.AddToCounts(culprit.CharacterObject, 1);
                }
                if (instance == scenario.ClientB) return;
                Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();

                // The native constructor requires settlement cultures, equipment and conversation assets.
                var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
                quest.StringId = "family_feud";
                quest.QuestGiver = giver;
                quest._targetNotable = instance.GetRegisteredObject<Hero>(notableId);
                quest._targetNotable.Clan.SetLeader(quest._targetNotable);
                AccessTools.Field(typeof(Quest), nameof(Quest._targetSettlement)).SetValue(quest, instance.GetRegisteredObject<Settlement>(villageId));
                quest._culprit = culprit;
                quest._culpritJoinedPlayerParty = joined;
                quest._rewardGold = 1250;
                quest._taskList = new MBList<QuestTaskBase>();
                AccessTools.Field(typeof(QuestBase), nameof(QuestBase._journalEntries)).SetValue(quest, new MBList<JournalLog>());
                giver.Issue.IssueQuest = quest;
                giver.Issue.IsTriedToSolveBefore = true;
                if (instance != owner) return;
                Game.Current.PlayerTroop = player.CharacterObject;
                Campaign.Current.MainParty = player.PartyBelongedTo;
                Campaign.Current.PlayerDefaultFaction = player.Clan;
                Campaign.Current.VisualTrackerManager ??= new VisualTrackerManager();
                quest.StartQuest();
            });
        }

        return (culpritId, townId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PickupAddsOneCompanionOrCancelsWhenTheOwnerHasNoSlot(bool full)
    {
        var (culpritId, _) = SetUpFeud(joined: false);
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var localQuest = (Quest)scenario.QuestOf(owner);
        var serverQuest = (Quest)scenario.QuestOf(server);
        server.Call(() =>
        {
            var clan = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Clan;
            var beforePickup = clan.CompanionLimit - (full ? 0 : 1);
            var toAdd = beforePickup - clan.Companions.Count;
            for (var i = 0; i < toAdd; i++)
                AddCompanionAction.Apply(clan, GameObjectCreator.CreateInitializedObject<Hero>());
            Assert.Equal(beforePickup, clan.Companions.Count);
            Assert.True(serverQuest.IsOngoing);
        });

        using var effects = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
            AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.ApplyByRemove)));
        var router = owner.Resolve<TestNetworkRouter>();
        router.PauseLink(owner.NetPeer, server.NetPeer);
        owner.Call(() =>
        {
            localQuest.CulpritJoinedPlayersArmy();
            localQuest.CulpritJoinedPlayersArmy();
        });
        router.ResumeLink(owner.NetPeer, server.NetPeer);
        environment.FlushCoalescer();

        Assert.Equal(new[] { FamilyFeudBranch.Recruit, FamilyFeudBranch.Recruit },
            owner.NetworkSentMessages.GetMessages<RequestQuestBranch>().Select(request => (FamilyFeudBranch)request.Proof));
        Assert.True(serverQuest._culpritJoinedPlayerParty);
        var endings = server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>();
        if (full)
        {
            Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(endings).Outcome);
            Assert.True(localQuest.IsFinalized);
            Assert.Single(effects.CallsFor(server), name => name == nameof(KillCharacterAction.ApplyByRemove));
        }
        else
        {
            Assert.Empty(endings);
            Assert.True(localQuest.IsOngoing);
            Assert.True(localQuest._culpritJoinedPlayerParty);
            Assert.Single(serverQuest.JournalEntries);
            Assert.Single(localQuest.JournalEntries);
        }

        foreach (var instance in Instances)
        {
            var culprit = instance.GetRegisteredObject<Hero>(culpritId);
            var clan = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Clan;
            Assert.Same(full ? null : clan, culprit.CompanionOf);
            Assert.Equal(full ? 0 : 1, instance.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId)
                .MemberRoster.GetTroopCount(culprit.CharacterObject));
            Assert.False(instance.GetRegisteredObject<MobileParty>(scenario.OtherPartyId).MemberRoster.Contains(culprit.CharacterObject));
        }
    }

    [Theory]
    [InlineData((byte)FamilyFeudBranch.Success, IssueOutcome.QuestSuccess, 1250, 60f, 1000f, -5)]
    [InlineData((byte)FamilyFeudBranch.OwnerKnockedOut, IssueOutcome.QuestFail, 0, 45f, 995f, 0)]
    [InlineData((byte)FamilyFeudBranch.CulpritDied, IssueOutcome.QuestFail, 0, 45f, 995f, 0)]
    [InlineData((byte)FamilyFeudBranch.CulpritBetrayed, IssueOutcome.QuestFail, 0, 45f, 995f, 5)]
    public void TheOwnerReportsTheFightOnceAndBothClientsSeeTheTownChange(
        byte branch, IssueOutcome outcome, int reward, float security, float prosperity, int notableRelation)
    {
        var (culpritId, townId) = SetUpFeud(joined: true);
        var server = scenario.Server;
        var owner = scenario.ClientA;
        using var effects = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)),
            AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.ApplyByRemove)));
        var player = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
        var observer = server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
        var target = server.GetRegisteredObject<Hero>(notableId);
        const string honor = "feud_honor";
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                var handle = instance.Resolve<TestNetworkRouter>().GetOrCreateFixtureHandle(honor);
                Assert.True(instance.ObjectManager.AddExisting(honor, DefaultTraits.Honor, handle));
                Campaign.Current.PlayerTraitDeveloper = new PropertyOwner<PropertyObject>();
            });
        var xp = server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
        xp[scenario.OwnerHeroId] = new Dictionary<string, int> { [honor] = 100 };
        xp[scenario.OtherHeroId] = new Dictionary<string, int> { [honor] = 100 };
        var relation = 0;
        server.Call(() => relation = CharacterRelationManager.GetHeroRelation(player, target));
        var gold = player.Gold;
        var otherGold = observer.Gold;
        var localQuest = (Quest)scenario.QuestOf(owner);
        owner.Call(() =>
        {
            if (branch == (byte)FamilyFeudBranch.OwnerKnockedOut)
            {
                // No main agent in the test mission. The owner's knockout takes priority over a knockdown.
                localQuest._checkForMissionEvents = true;
                localQuest._isNotableKnockedDownInMissionFight = true;
                localQuest.OnMissionEnd(null!);
            }
            else owner.Resolve<IOutcomeDispatcher>().BeforeQuestBranch(localQuest, branch);
        });
        var request = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal(branch, request.Proof);
        server.SimulateMessage(owner.NetPeer, request);
        environment.FlushCoalescer();

        Assert.Equal(outcome, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Equal(gold + reward, player.Gold);
        Assert.Equal(otherGold, observer.Gold);
        server.Call(() => Assert.Equal(relation + notableRelation, CharacterRelationManager.GetHeroRelation(player, target)));
        Assert.Equal(branch == (byte)FamilyFeudBranch.CulpritBetrayed ? 50 : 100, xp[scenario.OwnerHeroId][honor]);
        Assert.Equal(100, xp[scenario.OtherHeroId][honor]);
        var calls = effects.CallsFor(server);
        Assert.Single(calls, name => name == nameof(KillCharacterAction.ApplyByRemove));
        if (outcome == IssueOutcome.QuestSuccess)
            Assert.Single(calls, name => name == nameof(GainRenownAction.ApplyInternal));
        else Assert.DoesNotContain(nameof(GainRenownAction.ApplyInternal), calls);
        foreach (var client in environment.Clients)
        {
            Assert.DoesNotContain(nameof(KillCharacterAction.ApplyByRemove), effects.CallsFor(client));
            Assert.DoesNotContain(nameof(GainRenownAction.ApplyInternal), effects.CallsFor(client));
        }
        foreach (var instance in Instances)
        {
            var town = instance.GetRegisteredObject<Town>(townId);
            Assert.Equal(security, town.Security);
            Assert.Equal(prosperity, town.Prosperity);
            var culprit = instance.GetRegisteredObject<Hero>(culpritId);
            Assert.Null(culprit.CompanionOf);
            Assert.False(instance.GetRegisteredObject<MobileParty>(scenario.OwnerPartyId).MemberRoster.Contains(culprit.CharacterObject));
        }
        Assert.True(localQuest.IsFinalized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndingTheIssueFirstRemovesTheCompanionWithoutChargingFailure(bool questsDisabled)
    {
        var (culpritId, townId) = SetUpFeud(joined: true);
        var server = scenario.Server;
        var quest = (Quest)scenario.QuestOf(server);
        // The harness still has the IssueFinalized prefix installed. The purge must remove the companion before it.
        using var order = new MethodCallRecorder(Priority.First, true,
            AccessTools.Method(typeof(IssueBase), nameof(IssueBase.IssueFinalized)),
            AccessTools.Method(typeof(RemoveCompanionAction), nameof(RemoveCompanionAction.ApplyAfterQuest)));
        server.Call(() =>
        {
            var giver = server.GetRegisteredObject<Hero>(scenario.NotableId);
            var culprit = server.GetRegisteredObject<Hero>(culpritId);
            var owner = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            Assert.Same(owner.Clan, culprit.CompanionOf);
            Assert.Same(owner.PartyBelongedTo, culprit.PartyBelongedTo);
            if (questsDisabled)
            {
                var registry = new QuestTypeRegistry(server.Resolve<IEnumerable<IQuestTypeDescriptor>>(), TestQuestFeatureFlag.Off);
                using var purger = new UnregisteredIssuePurger(server.Resolve<IMessageBroker>(), registry,
                    TestQuestFeatureFlag.Off, server.Resolve<IIssueDismisser>());
                purger.Purge();
            }
            else giver.Issue.IssueFinalized();

            var detach = nameof(IssueBase.IssueFinalized);
            var remove = nameof(RemoveCompanionAction.ApplyAfterQuest);
            Assert.Equal(questsDisabled ? new[] { remove, detach } : new[] { detach, remove }, order.CallsFor(server));
            Assert.Null(giver.Issue);
            Assert.True(quest.IsFinalized);
            Assert.True(culprit.IsDead);
            Assert.Null(culprit.CompanionOf);
            Assert.DoesNotContain(culprit, owner.Clan.Companions);
            Assert.False(owner.PartyBelongedTo.MemberRoster.Contains(culprit.CharacterObject));
            var town = server.GetRegisteredObject<Town>(townId);
            Assert.Equal(50f, town.Security);
            Assert.Equal(1000f, town.Prosperity);
            Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
        }, new[] { AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)) });
    }
}
