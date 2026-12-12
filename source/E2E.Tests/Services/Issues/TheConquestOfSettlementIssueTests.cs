using Common.Util;
using E2E.Tests.Environment;
using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.CreationCapture;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Conversation;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Entity;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.TheConquestOfSettlement;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Issues;

using Issue = TheConquestOfSettlementIssueBehavior.TheConquestOfSettlementIssue;
using Quest = TheConquestOfSettlementIssueBehavior.TheConquestOfSettlementIssueQuest;

public sealed class TheConquestOfSettlementIssueTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly string issueOwnerId;
    private readonly string targetSettlementId;
    private string giverClanId = null!;
    private string ownerPartyId = null!;
    private string otherPartyId = null!;

    private EnvironmentInstance Server => environment.Server;

    public TheConquestOfSettlementIssueTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        issueOwnerId = environment.CreateRegisteredObject<Hero>();
        targetSettlementId = environment.CreateRegisteredObject<Settlement>();
    }

    public void Dispose() => environment.Dispose();

    private void CreateIssue(string? giverId = null)
    {
        giverId ??= issueOwnerId;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(giverId, out var issueOwner));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(targetSettlementId, out var target));

            var potential = new PotentialIssueData(
                (in PotentialIssueData _, Hero owner) => new Issue(owner, target),
                typeof(Issue),
                IssueBase.IssueFrequency.Common);

            Assert.True(Campaign.Current.IssueManager.CreateNewIssue(in potential, issueOwner));
        });
    }

    [Fact]
    public void ServerCreationUsesCapturedSettlementAndIdentityOnEveryClient()
    {
        Server.Call(() => Campaign.Current.IssueManager._nextIssueUniqueIndex = 41);
        foreach (var client in environment.Clients)
            client.Call(() => Campaign.Current.IssueManager._nextIssueUniqueIndex = 7);
        CreateIssue();

        var created = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueCreated>());
        Assert.Equal(issueOwnerId, created.IssueOwnerId);
        Assert.Equal(typeof(Issue).Name, created.IssueTypeName);
        Assert.False(string.IsNullOrEmpty(created.IssueId));
        Assert.Equal("issue_41", created.IssueId);

        foreach (var instance in new[] { Server }.Concat(environment.Clients))
        {
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var issueOwner));
                Assert.True(instance.ObjectManager.TryGetObject<Settlement>(targetSettlementId, out var target));
                var issue = Assert.IsType<Issue>(issueOwner.Issue);

                Assert.Equal(created.IssueId, issue.StringId);
                Assert.Same(target, issue._targetSettlement);
            });
        }
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("other", false)]
    [InlineData("none", false)]
    public void RoamingGiverRequiresThisPlayersEngagement(string engagedPlayer, bool allowed)
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        var ownerPartyId = RegisterPlayer(owner, "owner");
        var otherPartyId = RegisterPlayer(other, "other");
        var giverPartyId = PlaceGiverOnMap();
        CreateIssue();

        if (engagedPlayer != "none")
            BeginEngagement(engagedPlayer == "owner" ? owner : other,
                engagedPlayer == "owner" ? ownerPartyId : otherPartyId, giverPartyId);

        owner.Call(() => owner.Resolve<IMessageBroker>().Publish(this, new IssueConversationOpenedLocally(issueOwnerId)));

        Assert.Equal(allowed ? 1 : 0, Server.NetworkSentMessages.GetMessages<NetworkIssueConversationAllowed>().Count());
        Assert.Equal(allowed ? 0 : 1, Server.NetworkSentMessages.GetMessages<NetworkIssueConversationDenied>().Count());
        foreach (var instance in new[] { Server, owner, other })
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
                Assert.Equal(allowed && instance != other,
                    instance.Resolve<IIssueConversationTracker>().TryGet(issueOwnerId, "owner", giver.Issue.StringId));
            });
    }

    [Fact]
    public void RoamingGiverAttachedToAnArmyAcceptsTheHoldOnItsArmyLeader()
    {
        var owner = environment.Clients.First();
        var ownerPartyId = RegisterPlayer(owner, "owner");
        var giverPartyId = PlaceGiverOnMap();
        var leaderPartyId = environment.CreateRegisteredObject<MobileParty>();
        CreateIssue();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(giverPartyId, out var giverParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(leaderPartyId, out var leaderParty));
            giverParty.Army = new Army(GameObjectCreator.CreateInitializedObject<Kingdom>(), leaderParty, Army.ArmyTypes.Patrolling);
            giverParty.AttachedTo = leaderParty;
        });
        BeginEngagement(owner, ownerPartyId, leaderPartyId);

        owner.Call(() => owner.Resolve<IMessageBroker>().Publish(this, new IssueConversationOpenedLocally(issueOwnerId)));

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueConversationAllowed>());
    }

    [Fact]
    public void AcceptedMapOfferCreatesOnlyTheOwnersQuestAndServerMirror()
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        AcceptMapOffer();

        var accepted = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
        Assert.Equal("owner", accepted.ControllerId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        foreach (var instance in new[] { Server, owner, other })
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
                Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TryGetOwner(issueOwnerId, giver.Issue.StringId, out var controller));
                Assert.Equal("owner", controller);
                Assert.True(giver.Issue.IsSolvingWithQuest);
                if (instance == other) Assert.Null(giver.Issue.IssueQuest);
                else
                {
                    var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
                    Assert.True(quest.IsOngoing);
                    Assert.Single(quest.JournalEntries);
                }
            });
    }

    [Fact]
    public void ServerRefusesAnOwnerOutsideTheGiversKingdom()
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        AcceptMapOffer(ownerInGiversKingdom: false);

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        foreach (var instance in new[] { Server, owner, other })
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
                Assert.False(instance.Resolve<IIssueOwnershipRegistry>().TryGetOwner(issueOwnerId, giver.Issue.StringId, out _));
                Assert.Null(giver.Issue.IssueQuest);
                Assert.True(giver.Issue.IsOngoingWithoutQuest);
                Assert.False(giver.Issue.IsTriedToSolveBefore);
            });
    }

    [Fact]
    public void ServerOffersTheIssueAgainWhenStartingTheQuestFails()
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        var harmony = new Harmony($"{nameof(ServerOffersTheIssueAgainWhenStartingTheQuestFails)}.{Guid.NewGuid():N}");
        var apply = AccessTools.Method(typeof(TheConquestOfSettlementQuestSolutionAcceptStrategy), nameof(TheConquestOfSettlementQuestSolutionAcceptStrategy.Apply));
        FailingApplyContainer = Server.Container;
        harmony.Patch(apply, prefix: new HarmonyMethod(typeof(TheConquestOfSettlementIssueTests), nameof(FailOnTheServer)));
        try
        {
            AcceptMapOffer();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            FailingApplyContainer = null;
        }

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        foreach (var instance in new[] { Server, owner, other })
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
                Assert.False(instance.Resolve<IIssueOwnershipRegistry>().TryGetOwner(issueOwnerId, giver.Issue.StringId, out _));
                Assert.Null(giver.Issue.IssueQuest);
                Assert.True(giver.Issue.IsOngoingWithoutQuest);
                Assert.False(giver.Issue.IsTriedToSolveBefore);
            });
        Server.Call(() => Assert.DoesNotContain(Campaign.Current.QuestManager.Quests, quest => quest is Quest && quest.IsOngoing));
    }

    private static object? FailingApplyContainer;

    private static void FailOnTheServer()
    {
        if (GameInterface.ContainerProvider.TryGetContainer(out var container) && container == FailingApplyContainer)
            throw new InvalidOperationException("Stubbed accept failure");
    }

    [Fact]
    public void OwnersClientWaitsForTheServerWhenItReplaysAnOwnershipChange()
    {
        var owner = environment.Clients.First();
        AcceptMapOffer();

        // Clients replay the server's ownership changes under AllowedThread; the quest must not decide an outcome there
        owner.Call(() =>
        {
            Assert.True(owner.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
            Assert.True(owner.ObjectManager.TryGetObject<Settlement>(targetSettlementId, out var target));
            var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
            using (new AllowedThread())
            {
                AccessTools.Method(typeof(Quest), "OnSettlementOwnerChanged").Invoke(quest, new object?[]
                {
                    target, false, Hero.MainHero, giver, null, ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail.ByBarter,
                });
            }

            Assert.True(quest.IsOngoing);
            Assert.True(giver.Issue.IsSolvingWithQuest);
        });

        Assert.Empty(owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
    }

    [Fact]
    public void ServerRefusesASecondConquestOnlyForThePlayerWhoHoldsOne()
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        AcceptMapOffer(otherInGiversKingdom: true);
        var secondGiverId = AddSecondGiver();
        var secondGiverPartyId = PlaceGiverOnMap(secondGiverId);
        CreateIssue(secondGiverId);

        RequestQuest(owner, ownerPartyId, secondGiverId, secondGiverPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(secondGiverId, out var giver));
            Assert.True(giver.Issue.IsOngoingWithoutQuest);
            Assert.False(Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(secondGiverId, giver.Issue.StringId, out _));
        });

        RequestQuest(other, otherPartyId, secondGiverId, secondGiverPartyId);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Assert.Equal(new[] { "owner", "other" },
            Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>().Select(m => m.ControllerId));
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(secondGiverId, out var giver));
            Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(secondGiverId, giver.Issue.StringId, out var controller));
            Assert.Equal("other", controller);
        });
    }

    [Fact]
    public void TimeoutPenalizesOnlyTheOwnersRelationWithTheGiver()
    {
        AcceptMapOffer();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("owner", out var player));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("other", out var observer));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var ownerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(observer.HeroId, out var otherHero));
            var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
            var ownerRelation = giver.GetRelation(ownerHero);
            var otherRelation = giver.GetRelation(otherHero);

            // The harness campaign has no behaviors; vanilla applies the quest's relation change from this one
            var issues = new IssuesCampaignBehavior();
            issues.RegisterEvents();
            try
            {
                quest.CompleteQuestWithTimeOut();
            }
            finally
            {
                CampaignEvents.Instance.RemoveListeners(issues);
            }

            Assert.True(quest.IsFinalized);
            Assert.Equal(ownerRelation - 10, giver.GetRelation(ownerHero));
            Assert.Equal(otherRelation, giver.GetRelation(otherHero));
        });

        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SiegeCompletionRewardsOnlyTheOwnerAndOnlyAfterVictory(bool victory)
    {
        AcceptMapOffer();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(targetSettlementId, out var target));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("owner", out var player));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("other", out var observer));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var ownerHero));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(observer.HeroId, out var otherHero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var ownerParty));
            var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
            using (new AllowedThread())
            {
                ownerParty.ActualClan = giver.Clan;
                ownerHero.Clan = giver.Clan;
            }
            var ownerGold = ownerHero.Gold;
            var otherGold = otherHero.Gold;
            var ownerRelation = giver.GetRelation(ownerHero);
            var otherRelation = giver.GetRelation(otherHero);

            // The harness campaign has no behaviors; vanilla applies the quest's relation change from this one
            var issues = new IssuesCampaignBehavior();
            issues.RegisterEvents();
            try
            {
                CampaignEventDispatcher.Instance.SiegeCompleted(target, ownerParty, victory, MapEvent.BattleTypes.Siege);
            }
            finally
            {
                CampaignEvents.Instance.RemoveListeners(issues);
            }

            Assert.Equal(victory ? ownerGold + quest.RewardGold : ownerGold, ownerHero.Gold);
            Assert.Equal(otherGold, otherHero.Gold);
            Assert.Equal(victory ? ownerRelation + 5 : ownerRelation, giver.GetRelation(ownerHero));
            Assert.Equal(otherRelation, giver.GetRelation(otherHero));
            Assert.Equal(victory, quest.IsFinalized);
        });

        if (victory)
            Assert.Equal(IssueOutcome.QuestSuccess, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        else
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("other", false)]
    public void HostilityKeepsTheActualInitiatorWhenTheQuestOwnerIsSubstituted(string initiator, bool causedByOwner)
    {
        AcceptMapOffer();
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(initiator, out var player));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var hero));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party));
            Assert.True(Server.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var giver));
            var quest = Assert.IsType<Quest>(giver.Issue.IssueQuest);
            var patch = typeof(TheConquestOfSettlementEventPatches);
            using (new MainHeroSubstitutionScope(hero, party))
            {
                var arguments = new object?[] { quest, null };
                Assert.True((bool)AccessTools.Method(patch, "Prefix").Invoke(null, arguments)!);
                try
                {
                    Assert.Same(hero, TheConquestOfSettlementEventPatches.TriggeringHero);
                    Assert.Equal(causedByOwner, DiplomacyHelper.IsWarCausedByPlayer(null, null,
                        DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility));
                }
                finally
                {
                    AccessTools.Method(patch, "Finalizer").Invoke(null, new[] { arguments[1] });
                }
                Assert.Same(hero, ResolvedMainHeroContext.ResolvedMainHero);
            }
        });
    }

    private void AcceptMapOffer(bool ownerInGiversKingdom = true, bool otherInGiversKingdom = false)
    {
        var owner = environment.Clients.First();
        var other = environment.Clients.Last();
        ownerPartyId = RegisterPlayer(owner, "owner");
        otherPartyId = RegisterPlayer(other, "other");
        MakeOwnerEligible(ownerInGiversKingdom, otherInGiversKingdom);
        var giverPartyId = PlaceGiverOnMap();
        CreateIssue();
        foreach (var instance in new[] { Server }.Concat(environment.Clients))
            instance.Call(() =>
            {
                Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
                Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            });

        RequestQuest(owner, ownerPartyId, issueOwnerId, giverPartyId);
    }

    // Meets the giver's party on the map, opens its issue conversation and accepts the quest on that client
    private void RequestQuest(EnvironmentInstance client, string playerPartyId, string giverId, string giverPartyId)
    {
        // A party is engaged by one player at a time, so drop any earlier engagements first
        Server.Call(() =>
        {
            foreach (var peer in environment.Clients.Select(c => c.NetPeer))
                Server.Resolve<ConversationPartyTracker>().TryEndEngagement(peer, out _, out _);
        });
        BeginEngagement(client, playerPartyId, giverPartyId);
        client.Call(() => client.Resolve<IMessageBroker>().Publish(this, new IssueConversationOpenedLocally(giverId)));
        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(giverId, out var giver));
            Assert.True(giver.Issue.StartIssueWithQuest());
            Assert.IsType<Quest>(giver.Issue.IssueQuest).QuestAcceptedConsequences();
        });
    }

    // Another lord of the first giver's clan, so the same kingdom, war and fortification make it eligible
    private string AddSecondGiver()
    {
        var giverId = environment.CreateRegisteredObject<Hero>();
        foreach (var instance in new[] { Server }.Concat(environment.Clients))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(giverId, out var giver));
                Assert.True(instance.ObjectManager.TryGetObject<Clan>(giverClanId, out var clan));
                using (new AllowedThread())
                {
                    giver.Clan = clan;
                }
            });
        return giverId;
    }

    // The server runs vanilla's take conditions as the owner, so the giver's kingdom must be at war with the
    // target's, still hold a fortification, and count the owner's clan among its own
    private void MakeOwnerEligible(bool ownerInGiversKingdom, bool otherInGiversKingdom)
    {
        string ownerHeroId = null!;
        string otherHeroId = null!;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("owner", out var player));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("other", out var observer));
            ownerHeroId = player.HeroId;
            otherHeroId = observer.HeroId;
        });

        var giverKingdomId = environment.CreateRegisteredObject<Kingdom>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        var ownerClanId = environment.CreateRegisteredObject<Clan>();
        var otherClanId = environment.CreateRegisteredObject<Clan>();
        var enemyKingdomId = environment.CreateRegisteredObject<Kingdom>();
        var enemyClanId = environment.CreateRegisteredObject<Clan>();
        var giverFortId = environment.CreateRegisteredObject<Settlement>();
        var giverTownId = environment.CreateRegisteredObject<Town>();
        var targetTownId = environment.CreateRegisteredObject<Town>();

        foreach (var instance in new[] { Server }.Concat(environment.Clients))
            instance.Call(() =>
            {
                T Get<T>(string id) where T : class
                {
                    Assert.True(instance.ObjectManager.TryGetObject<T>(id, out var obj));
                    return obj;
                }

                var giverKingdom = Get<Kingdom>(giverKingdomId);
                var giverClan = Get<Clan>(giverClanId);
                var ownerClan = Get<Clan>(ownerClanId);
                var otherClan = Get<Clan>(otherClanId);
                var enemyKingdom = Get<Kingdom>(enemyKingdomId);
                var enemyClan = Get<Clan>(enemyClanId);
                var giverTown = Get<Town>(giverTownId);
                var targetTown = Get<Town>(targetTownId);

                using (new AllowedThread())
                {
                    giverClan._kingdom = giverKingdom;
                    ownerClan._kingdom = ownerInGiversKingdom ? giverKingdom : null;
                    otherClan._kingdom = otherInGiversKingdom ? giverKingdom : null;
                    enemyClan._kingdom = enemyKingdom;
                    Get<Hero>(issueOwnerId).Clan = giverClan;
                    Get<Hero>(ownerHeroId).Clan = ownerClan;
                    Get<Hero>(otherHeroId).Clan = otherClan;

                    Get<Settlement>(giverFortId).SetSettlementComponent(giverTown);
                    giverTown._ownerClan = giverClan;
                    giverClan.OnFortificationAdded(giverTown);

                    Get<Settlement>(targetSettlementId).SetSettlementComponent(targetTown);
                    targetTown._ownerClan = enemyClan;

                    // Kingdoms made here share an unset Id, so their stance is keyed by argument order
                    FactionManager.DeclareWar(giverKingdom, enemyKingdom);
                    FactionManager.DeclareWar(enemyKingdom, giverKingdom);
                }
            });
    }

    private string RegisterPlayer(EnvironmentInstance client, string controllerId)
    {
        var heroId = environment.CreateRegisteredObject<Hero>();
        var partyId = environment.CreateRegisteredObject<MobileParty>();
        Server.Call(() => Assert.True(Server.Resolve<IPlayerManager>().AddPlayer(new Player(controllerId, heroId, partyId, "", ""))));
        environment.ConnectRegisteredPlayer(client, controllerId);
        client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
        return partyId;
    }

    private string PlaceGiverOnMap(string? giverId = null)
    {
        giverId ??= issueOwnerId;
        var partyId = environment.CreateRegisteredObject<MobileParty>();
        foreach (var instance in new[] { Server }.Concat(environment.Clients))
            instance.Call(() =>
            {
                Assert.True(instance.ObjectManager.TryGetObject<Hero>(giverId, out var giver));
                Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
                using (new AllowedThread())
                {
                    giver.PartyBelongedTo = party;
                    giver.StayingInSettlement = null;
                    party.CurrentSettlement = null;
                }
            });
        return partyId;
    }

    private void BeginEngagement(EnvironmentInstance client, string playerPartyId, string giverPartyId)
    {
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(playerPartyId, out var playerParty));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(giverPartyId, out var giverParty));
            Assert.True(Server.ObjectManager.TryGetId(playerParty.Party, out var playerPartyBaseId));
            Assert.True(Server.ObjectManager.TryGetId(giverParty.Party, out var giverPartyBaseId));
            Assert.True(Server.Resolve<ConversationPartyTracker>().TryBeginEngagement(
                client.NetPeer, playerPartyBaseId, giverPartyBaseId, wasAiDisabled: false));
        });
    }

    [Fact]
    public void ClientCannotCreateAConquestIssue()
    {
        var client = environment.Clients.First();

        client.Call(() =>
        {
            Assert.True(client.ObjectManager.TryGetObject<Hero>(issueOwnerId, out var issueOwner));
            Assert.True(client.ObjectManager.TryGetObject<Settlement>(targetSettlementId, out var target));

            var potential = new PotentialIssueData(
                (in PotentialIssueData _, Hero owner) => new Issue(owner, target),
                typeof(Issue),
                IssueBase.IssueFrequency.Common);

            Assert.False(Campaign.Current.IssueManager.CreateNewIssue(in potential, issueOwner));
            Assert.Null(issueOwner.Issue);
        });

        Assert.Empty(client.NetworkSentMessages.GetMessages<NetworkIssueCreated>());
    }
}
