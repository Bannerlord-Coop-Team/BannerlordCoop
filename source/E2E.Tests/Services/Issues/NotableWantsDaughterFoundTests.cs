using Common.Messaging;
using Common.Util;
using Coop.Core.Client.Services.Heroes.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Dispatch;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Dismissal;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Framework.Registries;
using GameInterface.Services.Locations.Messages.Conversation;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.Villages.Interfaces;
using GameInterface.Tests.Services.Issues;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Branch = GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.NotableWantsDaughterFoundBranch;
using Issue = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssue;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Use different village rolls on the two machines and real server-created heroes.</summary>
public sealed class NotableWantsDaughterFoundTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly Harmony templates = new($"daughter-templates-{Guid.NewGuid()}");
    private readonly MethodCallRecorder presentation;
    private readonly StubIssuePreconditions preconditions = new(typeof(Issue));
    private readonly string townId;
    private readonly string targetId;

    public NotableWantsDaughterFoundTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        var boundId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        var home = environment.CreateRegisteredObject<Settlement>();
        targetId = environment.CreateRegisteredObject<Settlement>();
        var other = environment.CreateRegisteredObject<Settlement>();
        var villages = new[] { home, targetId, other };
        var components = villages.Select(_ => environment.CreateRegisteredObject<Village>()).ToArray();

        scenario = new QuestScenario(environment, (EnvironmentInstance instance, Hero giver) =>
        {
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            var bound = instance.GetRegisteredObject<Settlement>(boundId);
            var town = instance.GetRegisteredObject<Town>(townId);
            bound.SetSettlementComponent(town);
            town.Security = 50f;
            town.Prosperity = 1000f;
            for (var i = 0; i < villages.Length; i++)
            {
                var village = instance.GetRegisteredObject<Village>(components[i]);
                instance.GetRegisteredObject<Settlement>(villages[i]).SetSettlementComponent(village);
                if (i == 0 || i == (instance == environment.Server ? 1 : 2)) village.Bound = bound;
            }
            town._ownerClan = giver.Clan;
            giver.Clan = null;
            giver.StayingInSettlement = instance.GetRegisteredObject<Settlement>(home);
            giver.Occupation = Occupation.RuralNotable;
            return new Issue(giver);
        });

        // The test campaign has no wanderer or bandit templates, dialogue assets or obituaries.
        var useTemplate = new HarmonyMethod(typeof(NotableWantsDaughterFoundTests), nameof(UseGiverTemplate));
        templates.Patch(AccessTools.Method(typeof(CharacterHelper), nameof(CharacterHelper.GetRandomCompanionTemplateWithPredicate)), prefix: useTemplate);
        templates.Patch(AccessTools.Method(typeof(Quest), nameof(Quest.GetRogueCharacterBasedOnCulture)), prefix: useTemplate);
        presentation = new MethodCallRecorder(Priority.First,
            AccessTools.Method(typeof(Quest), nameof(Quest.SetDialogs)),
            AccessTools.Method(typeof(StringHelpers), nameof(StringHelpers.SetCharacterProperties)),
            AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)),
            AccessTools.Method(typeof(GainRenownAction), nameof(GainRenownAction.ApplyInternal)));
    }

    private static bool UseGiverTemplate(ref CharacterObject __result)
    {
        __result = Campaign.Current.IssueManager.Issues.Values.OfType<Issue>().Single().IssueOwner.Template;
        return false;
    }

    public void Dispose()
    {
        presentation.Dispose();
        templates.UnpatchAll(templates.Id);
        environment.Dispose();
        preconditions.Dispose();
    }

    [Theory]
    [InlineData(IssueOutcome.QuestSuccess, "asVE53ac")]
    [InlineData(IssueOutcome.QuestFail, "ak2EMWWR")]
    public void MissionEndUsesTheServersPairAndAppliesOneOutcomeToAllThreeMachines(IssueOutcome expected, string logId)
    {
        var search = StartSearch();
        var server = scenario.Server;
        var owner = scenario.ClientA;
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var daughter = instance.GetRegisteredObject<Hero>(search.HeroIds[0]);
                var rogue = instance.GetRegisteredObject<Hero>(search.HeroIds[1]);
                Assert.Same(daughter, Assert.Single(giver.Children, child => child == daughter));
                Assert.True(daughter.HiddenInEncyclopedia);
                Assert.True(rogue.HiddenInEncyclopedia);
                if (instance == scenario.ClientB)
                {
                    Assert.Null(giver.Issue.IssueQuest);
                    return;
                }
                var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
                Assert.Same(daughter, quest._daughterHero);
                Assert.Same(rogue, quest._rogueHero);
                Assert.Same(instance.GetRegisteredObject<Settlement>(targetId).Village, quest._targetVillage);
            });
        }

        using var nativeState = new NativeHeroStateScope();
        owner.Call(() =>
        {
            search.Local._isQuestTargetMission = true;
            if (expected == IssueOutcome.QuestFail) search.Local.PlayerAcceptedDaughtersEscape();
            else search.Local._isDaughterPersuaded = true;
            search.Local.OnMissionEnded(null!);
        });
        var request = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        server.SimulateMessage(owner.NetPeer, request);
        AssertEnded(search, expected, logId);
    }

    [Fact]
    public void ServerTimeoutBeatsALateMissionResult()
    {
        var search = StartSearch();
        using var nativeState = new NativeHeroStateScope();
        var owner = scenario.ClientA;
        var server = scenario.Server;
        var router = server.Resolve<TestNetworkRouter>();
        router.PauseLink(owner.NetPeer, server.NetPeer);
        owner.Call(() =>
        {
            search.Local._isQuestTargetMission = true;
            search.Local._isDaughterPersuaded = true;
            search.Local.OnMissionEnded(null!);
        });
        Assert.Equal((byte)Branch.Persuaded, Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>()).Proof);
        scenario.ExpireQuest(owner);
        server.Call(() => Campaign.Current.QuestManager.HourlyTick());
        router.ResumeLink(owner.NetPeer, server.NetPeer);
        router.DrainReady();

        AssertEnded(search, IssueOutcome.QuestTimeOut, "KAvwytDK");
    }

    [Fact]
    public void RepeatedWinChargesOneHostileActionAndOnlyCapturePays()
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        foreach (var instance in new[] { server, owner, scenario.ClientB })
        {
            instance.Call(() =>
            {
                foreach (var trait in new[] { DefaultTraits.Honor, DefaultTraits.Mercy })
                {
                    var id = "daughter_" + trait.StringId;
                    var handle = instance.Resolve<TestNetworkRouter>().GetOrCreateFixtureHandle(id);
                    Assert.True(instance.ObjectManager.AddExisting(id, trait, handle));
                }
                Campaign.Current.PlayerTraitDeveloper = new PropertyOwner<PropertyObject>();
            });
        }

        var search = StartSearch();
        using var nativeState = new NativeHeroStateScope();
        server.Call(() =>
        {
            var xp = server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
            foreach (var id in new[] { scenario.OwnerHeroId, scenario.OtherHeroId })
                xp[id] = new Dictionary<string, int> { ["daughter_Honor"] = 100, ["daughter_Mercy"] = 100 };
        });

        owner.Call(() => search.Local.StartConversationAfterFight(true));
        var win = Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal((byte)Branch.WonFight, win.Proof);
        server.SimulateMessage(owner.NetPeer, win);
        server.Call(() =>
        {
            var xp = server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
            Assert.Equal(50, xp[scenario.OwnerHeroId]["daughter_Honor"]);
            Assert.Equal(50, xp[scenario.OwnerHeroId]["daughter_Mercy"]);
            Assert.All(xp[scenario.OtherHeroId].Values, value => Assert.Equal(100, value));
            Assert.True(search.Mirror.IsOngoing);
            Assert.Equal(search.Gold, server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
        });
        Assert.Empty(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());

        owner.Call(() =>
        {
            Assert.True(search.Local.IsOngoing);
            search.Local._isQuestTargetMission = true;
            search.Local._isDaughterCaptured = true;
            search.Local.OnMissionEnded(null!);
        });
        Assert.Single(owner.NetworkSentMessages.GetMessages<RequestQuestBranch>(), request => request.Proof == (byte)Branch.Captured);
        AssertEnded(search, IssueOutcome.QuestSuccess, "asVE53ac");
    }

    [Fact]
    public void LosingTheFightCostsTheOwnerFiveRelationWithTheDaughter()
    {
        var search = StartSearch();
        using var nativeState = new NativeHeroStateScope();
        scenario.Server.Call(() =>
        {
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            using (new AllowedThread()) owner.Clan.SetLeader(owner);
        });
        scenario.ClientA.Call(() =>
        {
            search.Local._isQuestTargetMission = true;
            search.Local.StartConversationAfterFight(false);
            search.Local.OnMissionEnded(null!);
        });

        AssertEnded(search, IssueOutcome.QuestFail, "i1sth9Ls");
        scenario.Server.Call(() =>
        {
            var owner = scenario.Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            Assert.Equal(-5, CharacterRelationManager.GetHeroRelation(owner, search.Mirror._daughterHero));
        });
    }

    [Theory]
    [InlineData(true, IssueOutcome.QuestFail, "bqeWVVEE")]
    [InlineData(false, IssueOutcome.QuestCancel, "vW6kBki9")]
    public void WarBlamesOnlyTheOwnerWhoStartedIt(bool ownerAttacked, IssueOutcome outcome, string logId)
    {
        var search = StartSearch();
        using var nativeState = new NativeHeroStateScope();
        var server = scenario.Server;
        server.Call(() =>
        {
            var giver = search.Mirror.QuestGiver;
            var owner = server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            using (new AllowedThread())
            {
                giver._homeSettlement = giver.CurrentSettlement;
                owner.Clan.Id = new MBGUID(1);
                server.GetRegisteredObject<Town>(townId).OwnerClan.Id = new MBGUID(2);
            }
            VillageHostileFactionStanceHelper.ApplyWarStance(owner.MapFaction, giver.MapFaction);
            var previous = ResolvedMainHeroContext.ResolvedMainHero;
            try
            {
                ResolvedMainHeroContext.ResolvedMainHero = ownerAttacked ? owner : server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
                CampaignEventDispatcher.Instance.OnWarDeclared(owner.MapFaction, giver.MapFaction,
                    DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility);
            }
            finally
            {
                ResolvedMainHeroContext.ResolvedMainHero = previous;
            }
            Assert.Null(QuestWarInitiatorPatches.Initiator);
        });

        AssertEnded(search, outcome, logId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RaidCancelsTheSearchAndRemovesThePairOnlyAtTheGiversVillage(bool giverVillage)
    {
        var search = StartSearch();
        using var nativeState = new NativeHeroStateScope();
        var server = scenario.Server;
        var mapEventId = environment.CreateRegisteredObject<MapEvent>();
        server.Call(() =>
        {
            var raid = server.GetRegisteredObject<MapEvent>(mapEventId);
            var village = giverVillage ? search.Mirror.QuestGiver.CurrentSettlement : search.Mirror._targetVillage.Settlement;
            raid.SetBattleType(MapEvent.BattleTypes.Raid);
            raid.SetMapEventSettlement(village);
            CampaignEventDispatcher.Instance.RaidCompleted(BattleSideEnum.Attacker, (RaidEventComponent)raid.Component);
        });

        if (giverVillage)
        {
            AssertEnded(search, IssueOutcome.QuestCancel, "aN85Kfnq");
            return;
        }

        Assert.Empty(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.True(search.Local.IsOngoing);
        Assert.True(search.Mirror.IsOngoing);
        Assert.All(search.HeroIds, id => Assert.True(server.GetRegisteredObject<Hero>(id).IsAlive));
    }

    private readonly record struct Search(Quest Local, Quest Mirror, string[] HeroIds, int Gold);

    private Search StartSearch()
    {
        var server = scenario.Server;
        var owner = scenario.ClientA;
        scenario.Accept(owner);
        environment.FlushCoalescer();
        var accepted = Assert.Single(server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>(),
            message => message.CreatedHeroIds != null);
        var local = Assert.IsType<Quest>(scenario.QuestOf(owner));
        var mirror = Assert.IsType<Quest>(scenario.QuestOf(server));
        owner.Call(() =>
        {
            using (new AllowedThread()) local.StartQuest();
        });
        return new Search(local, mirror, accepted.CreatedHeroIds, server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
    }

    private void AssertEnded(Search search, IssueOutcome expected, string logId)
    {
        environment.FlushCoalescer();
        var server = scenario.Server;
        var owner = scenario.ClientA;
        var success = expected == IssueOutcome.QuestSuccess;
        var failed = expected == IssueOutcome.QuestFail || expected == IssueOutcome.QuestTimeOut;
        Assert.Equal(expected, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.True(search.Mirror.IsFinalized);
        Assert.True(search.Local.IsFinalized);
        Assert.Equal(search.Gold + (success ? search.Mirror.RewardGold : 0), server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Gold);
        Assert.Single(search.Local.JournalEntries, entry => entry.LogText.GetID() == logId);
        var changes = server.NetworkSentMessages.GetMessages<NetworkHeroStateChanged>();
        foreach (var id in search.HeroIds)
            Assert.Single(changes, change => change.HeroId == id && change.HeroState == (int)Hero.CharacterStates.Dead);

        foreach (var (instance, machine) in new[] { (server, "server"), (owner, "owner"), (scenario.ClientB, "observer") })
        {
            instance.Call(() =>
            {
                Assert.Null(instance.GetRegisteredObject<Hero>(scenario.NotableId).Issue);
                var town = instance.GetRegisteredObject<Town>(townId);
                var security = expected switch
                {
                    IssueOutcome.QuestSuccess => 60f,
                    IssueOutcome.QuestCancel => 50f,
                    _ => 45f,
                };
                Assert.Equal(security, town.Security);
                Assert.Equal(failed ? 995f : 1000f, town.Prosperity);
                Assert.All(search.HeroIds, id =>
                {
                    var hero = instance.GetRegisteredObject<Hero>(id);
                    Assert.True(hero.IsDead, $"{machine} still has {id} in state {hero.HeroState}");
                });
            });
        }
    }

    [Fact]
    public void VisitorCannotReserveEitherHeroBeforeTheOwnerTalksToThem()
    {
        scenario.Accept(scenario.ClientA);
        var server = scenario.Server;
        var quest = Assert.IsType<Quest>(scenario.QuestOf(server));
        server.Call(() =>
        {
            // QuestScenario normally leaves the location identity blank for both players.
            foreach (var player in new[] { scenario.PlayerA, scenario.PlayerB })
            {
                var character = server.GetRegisteredObject<Hero>(player.HeroId).CharacterObject;
                if (!server.ObjectManager.TryGetId(character, out var id))
                    Assert.True(server.ObjectManager.AddExisting(id = player.HeroId + "_character", character));
                Assert.True(server.Resolve<IPlayerManager>().ReplacePlayer(player,
                    new Player(player.ControllerId, player.HeroId, player.MobilePartyId, player.ClanId, id)));
            }
        });

        foreach (var hero in new[] { quest._daughterHero, quest._rogueHero })
        {
            server.NetworkSentMessages.Clear();
            Assert.True(server.ObjectManager.TryGetId(hero.CharacterObject, out var id));
            server.SimulateMessage(scenario.ClientB.NetPeer, new NetworkRequestLocationConversation("village_center", id, 1));
            server.SimulateMessage(scenario.ClientA.NetPeer, new NetworkRequestLocationConversation("village_center", id, 2));
            Assert.Equal(1, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkLocationConversationDenied>()).Generation);
            Assert.Equal(2, Assert.Single(server.NetworkSentMessages.GetMessages<NetworkAllowLocationConversation>()).Generation);
            server.SimulateMessage(scenario.ClientA.NetPeer, new NetworkLocationConversationEnded());
        }
    }

    [Fact]
    public void LoadingWithQuestsOffRemovesBothSavedHeroesBeforeThePurgerDetachesTheQuest()
    {
        scenario.Accept(scenario.ClientA);
        var server = scenario.Server;
        var search = Assert.IsType<Quest>(scenario.QuestOf(server));
        server.Call(() =>
        {
            // Record entry before the enabled IssueFinalized prefix can help the quests-off purge.
            using var order = new MethodCallRecorder(Priority.First, true,
                AccessTools.Method(typeof(QuestHeroCleanup), nameof(QuestHeroCleanup.Remove)),
                AccessTools.Method(typeof(IssueBase), nameof(IssueBase.IssueFinalized)));
            var registry = new QuestTypeRegistry(Array.Empty<IQuestTypeDescriptor>(), TestQuestFeatureFlag.Off);
            using var broker = new MessageBroker();
            using var purger = new UnregisteredIssuePurger(broker, registry, TestQuestFeatureFlag.Off, server.Resolve<IIssueDismisser>());
            purger.Purge();

            Assert.Equal(new[] { nameof(QuestHeroCleanup.Remove), nameof(IssueBase.IssueFinalized) }, order.CallsFor(server));
            Assert.True(search.IsFinalized);
            Assert.True(search._daughterHero.IsDead);
            Assert.True(search._rogueHero.IsDead);
            Assert.Null(search.QuestGiver.Issue);
        });
    }
}
