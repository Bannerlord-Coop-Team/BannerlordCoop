using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.CreationCapture;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Quests.TheSpyParty;
using GameInterface.Services.Villages.Interfaces;
using HarmonyLib;
using SandBox;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Detail = TaleWorlds.CampaignSystem.Actions.DeclareWarAction.DeclareWarDetail;
using Issue = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssue;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercises the vanilla town menu, the owner's branch request and the server's real consequences.</summary>
public class TheSpyPartyTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string settlementId;
    private readonly string townId;
    private readonly string giverClanId;

    private EnvironmentInstance Owner => scenario.ClientA;
    private EnvironmentInstance Server => scenario.Server;
    private IEnumerable<EnvironmentInstance> Instances => environment.Clients.Prepend(Server);

    public TheSpyPartyTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        settlementId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Town>();
        giverClanId = environment.CreateRegisteredObject<Clan>();
        var ownerClanId = environment.CreateRegisteredObject<Clan>();
        var otherClanId = environment.CreateRegisteredObject<Clan>();
        scenario = new QuestScenario(environment, (EnvironmentInstance instance, string giverId) =>
        {
            using var allowed = new AllowedThread();
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            var giver = instance.GetRegisteredObject<Hero>(giverId);
            var settlement = instance.GetRegisteredObject<Settlement>(settlementId);
            var town = instance.GetRegisteredObject<Town>(townId);
            settlement.SetSettlementComponent(town);
            giver.Occupation = Occupation.Lord;
            giver.Clan = instance.GetRegisteredObject<Clan>(giverClanId);
            giver.Clan.SetLeader(giver);
            giver.StayingInSettlement = settlement;
            town.OwnerClan = giver.Clan;
            town.Prosperity = 1000f;
            town.Security = town.Loyalty = 50f;
            var behavior = new IssuesCampaignBehavior();
            CampaignEvents.OnIssueUpdatedEvent.AddNonSerializedListener(behavior, behavior.OnIssueUpdated);
        });

        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using var allowed = new AllowedThread();
                Campaign.Current.PlayerTraitDeveloper = new PropertyOwner<PropertyObject>();
                var other = instance.GetRegisteredObject<Hero>(scenario.OtherHeroId);
                other.Clan = instance.GetRegisteredObject<Clan>(otherClanId);
                other.Clan.SetLeader(other);
                var owner = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
                owner.Clan = instance.GetRegisteredObject<Clan>(ownerClanId);
                owner.Clan.SetLeader(owner);
                owner.Clan.Renown = 0;
                owner.Gold = 1000;
                owner.SetTraitLevel(DefaultTraits.Honor, 0);
                owner.PartyBelongedTo.CurrentSettlement = instance.GetRegisteredObject<Settlement>(settlementId);
                if (instance == Server) return;
                var player = instance == Owner ? owner : other;
                Game.Current.PlayerTroop = player.CharacterObject;
                Campaign.Current.MainParty = player.PartyBelongedTo;
                Campaign.Current.PlayerDefaultFaction = player.Clan;
            });
        }
        environment.FlushCoalescer();
    }

    public void Dispose() => environment.Dispose();

    private Quest Accept()
    {
        Server.Call(() =>
        {
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            var town = Server.GetRegisteredObject<Settlement>(settlementId);
            var offer = new PotentialIssueData((in PotentialIssueData _, Hero hero) => new Issue(hero, town),
                typeof(Issue), IssueBase.IssueFrequency.Rare, town);
            Assert.True(Campaign.Current.IssueManager.CreateNewIssue(in offer, giver));
        });
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueCreated>());
        Owner.Call(() =>
        {
            using var difficulty = new IssueDifficultyOverride(0.5f);
            scenario.Accept(Owner);
        });
        var quest = Assert.IsType<Quest>(scenario.QuestOf(Owner));
        Owner.Call(() =>
        {
            quest.QuestAcceptedConsequences();
            Assert.True(quest._addSpyNpcsToSettlement);
            Assert.Single(quest.JournalEntries);
        });
        return quest;
    }

    [Fact]
    public void TownMenuAttachesTheQuestLogicToTheDuel()
    {
        var quest = Accept();
        Owner.Call(() =>
        {
            var complex = new LocationComplex();
            var arena = new Location("arena", null, null, 0, false, false, null, null, null, null,
                new[] { "arena_empire_a", "arena_empire_a", "arena_empire_a", "arena_empire_a" }, complex);
            complex._locations.Add("arena", arena);
            quest._selectedSettlement.LocationComplex = complex;
            quest._selectedSettlement.Town.Buildings ??= new();
            Campaign.Current.LocationEncounter = new TownEncounter(quest._selectedSettlement);
            Campaign.Current.CampaignMissionManager = new CampaignMissionManager();
            Campaign.Current.GameMenuManager.NextLocation = arena;
            quest._duelCharacter = quest._selectedSpy.CharacterObject;
            quest._startFightWithSpy = true;

            // Stub only scene setup and loading. The town menu must pass the quest callback through both mission launchers.
            var harmony = new Harmony("e2e.spy-arena");
            var previousStates = GameStateManager.Current;
            var previousMission = Mission._current;
            try
            {
                harmony.Patch(AccessTools.Method(typeof(SandBoxMissions), nameof(SandBoxMissions.CreateSandBoxMissionInitializerRecord)),
                    prefix: new HarmonyMethod(typeof(TheSpyPartyTests), nameof(SkipSceneSetup)));
                harmony.Patch(AccessTools.Method(typeof(MissionState), nameof(MissionState.OpenNew)),
                    prefix: new HarmonyMethod(typeof(TheSpyPartyTests), nameof(OpenMissionShell)));
                var states = Game.Current.GameStateManager;
                states._gameStates.Add(states.CreateState<MapState>());
                GameStateManager._current = states;
                var menu = ObjectHelper.SkipConstructor<MenuContext>();
                menu.GameMenu = new GameMenu("town");
                menu.GameMenu.PreInit(menu);

                Assert.Null(Campaign.Current.GameMenuManager.NextLocation);
                Assert.Single(Mission.Current.MissionBehaviors.OfType<TheSpyPartyDuelLogic>());
            }
            finally
            {
                GameStateManager._current = previousStates;
                Mission._current = previousMission;
                harmony.UnpatchAll(harmony.Id);
            }
        });
    }

    private static bool SkipSceneSetup() => false;

    private static bool OpenMissionShell(ref Mission __result)
    {
        Mission._current = __result = new MockMission().Shell;
        return false;
    }

    [Theory]
    [InlineData(true, true, "YIxpNP4k")]
    [InlineData(false, true, "tTKpOFRK")]
    [InlineData(true, false, "hJ1SFkmq")]
    [InlineData(false, false, "dOdp1aKA")]
    public void DuelSettlesOnceEvenWhenTheOwnerLeftTownDuringTheFight(bool foundSpy, bool won, string ending)
    {
        var quest = Accept();
        var mirror = Assert.IsType<Quest>(scenario.QuestOf(Server));
        Assert.Equal(quest._suspectList.IndexOf(quest._selectedSpy), mirror._suspectList.IndexOf(mirror._selectedSpy));
        scenario.ClientB.Call(() => Assert.Null(scenario.ClientB.GetRegisteredObject<Hero>(scenario.NotableId).Issue.IssueQuest));
        Server.Call(() =>
        {
            using var allowed = new AllowedThread();
            Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).PartyBelongedTo.CurrentSettlement = null;
        });
        Server.Resolve<TestNetworkRouter>().ReceiveContext = TestNetworkReceiveContext.PollerThread;
        Owner.Call(() =>
        {
            // The headless campaign has no agents. Supply the challenge decision and the arena's winner.
            quest._playerManagedToFindSpy = foundSpy;
            var party = Hero.MainHero.PartyBelongedTo;
            using (new AllowedThread()) party.CurrentSettlement = null;
            quest.OnFightEnd(won ? CharacterObject.PlayerCharacter : quest.QuestGiver.CharacterObject);
            new TheSpyPartyDuelLogic(quest).OnEndMissionInternal();
            Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());

            // Return to the original town while the server still has the first request queued.
            using (new AllowedThread()) party.CurrentSettlement = quest._selectedSettlement;
            var menu = ObjectHelper.SkipConstructor<MenuContext>();
            menu.GameMenu = new GameMenu("town");
            menu.GameMenu.PreInit(menu);
            menu.GameMenu.PreInit(menu);
            Assert.True(quest.IsOngoing);
        });
        environment.PumpAndFlush();

        IssueOutcome outcome;
        float prosperity, security, loyalty, renown;
        int gold, relation;
        if (foundSpy && won)
        {
            outcome = IssueOutcome.QuestSuccess;
            prosperity = 1005f;
            security = loyalty = 50f;
            gold = 1000 + quest.RewardGold;
            renown = 1f;
            relation = 5;
        }
        else
        {
            outcome = IssueOutcome.QuestFail;
            prosperity = 1000f;
            security = loyalty = 40f;
            gold = 1000;
            renown = 0f;
            relation = -5;
        }

        Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestBranch>());
        Assert.Equal(outcome,
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Owner.Call(() =>
        {
            Assert.True(quest.IsFinalized);
            Assert.Equal(2, quest.JournalEntries.Count);
            Assert.Equal(ending, quest.JournalEntries.Last().LogText.GetID());
        });
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                var town = instance.GetRegisteredObject<Town>(townId);
                var giver = instance.GetRegisteredObject<Hero>(scenario.NotableId);
                var owner = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
                Assert.Null(giver.Issue);
                Assert.Equal(prosperity, town.Prosperity);
                Assert.Equal(security, town.Security);
                Assert.Equal(loyalty, town.Loyalty);
                Assert.Equal(gold, owner.Gold);
                Assert.Equal(renown, owner.Clan.Renown);
                Assert.Equal(relation, owner.GetRelation(giver));
                Assert.Equal(0, instance.GetRegisteredObject<Hero>(scenario.OtherHeroId).GetRelation(giver));
            });
        }
        scenario.PlayerA.CrimeRatings.TryGetValue(giverClanId, out var crimeRating);
        Assert.Equal(won && !foundSpy ? 10f : 0f, crimeRating);
        Assert.False(scenario.PlayerB.CrimeRatings.ContainsKey(giverClanId));
    }

    [Theory]
    [InlineData(Detail.CausedByPlayerHostility, true, IssueOutcome.QuestFail)]
    [InlineData(Detail.CausedByPlayerHostility, false, IssueOutcome.QuestCancel)]
    [InlineData(Detail.CausedByCrimeRatingChange, true, IssueOutcome.QuestFail)]
    [InlineData(Detail.CausedByCrimeRatingChange, false, IssueOutcome.QuestCancel)]
    public void WarFailsTheInvestigationOnlyWhenTheOwnerStartedIt(Detail detail, bool ownerStartedWar, IssueOutcome expected)
    {
        Accept();
        Server.Call(() =>
        {
            var giver = Server.GetRegisteredObject<Hero>(scenario.NotableId);
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var actor = ownerStartedWar ? owner : Server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            using (new AllowedThread())
            {
                owner.Clan.Id = new MBGUID(1);
                giver.Clan.Id = new MBGUID(2);
                if (actor != owner) actor.Clan = owner.Clan;
            }
            VillageHostileFactionStanceHelper.ApplyWarStance(giver.MapFaction, owner.MapFaction);
            using var scope = new MainHeroSubstitutionScope(actor, actor.PartyBelongedTo);
            if (detail == Detail.CausedByCrimeRatingChange)
            {
                // Even when the other player triggered the war, vanilla would blame the owner at this rating.
                var rating = Campaign.Current.Models.CrimeModel.DeclareWarCrimeRatingThreshold + 1f;
                scenario.PlayerA.CrimeRatings[giverClanId] = rating;
                scenario.PlayerB.CrimeRatings[giverClanId] = rating;
                CampaignEventDispatcher.Instance.OnWarDeclared(giver.MapFaction, owner.MapFaction, detail);
            }
            else
            {
                CampaignEventDispatcher.Instance.OnWarDeclared(owner.MapFaction, giver.MapFaction, detail);
            }
        });

        Assert.Equal(expected, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Fact]
    public void TimeoutBetweenTheChallengeAndTheTownMenuClearsThePendingArena()
    {
        var quest = Accept();
        scenario.ExpireQuest(Owner);
        Owner.Call(() =>
        {
            var complex = new LocationComplex();
            var arena = new Location("arena", null, null, 0, false, false, null, null, null, null, new string[4], complex);
            complex._locations.Add("arena", arena);
            quest._selectedSettlement.LocationComplex = complex;
            quest._startFightWithSpy = true;
            Campaign.Current.GameMenuManager.NextLocation = arena;
            quest.CompleteQuestWithTimeOut();
        });
        environment.FlushCoalescer();

        // Owner.Call flushes the timeout request and the server's reply after the callback returns.
        Assert.Equal(IssueOutcome.QuestTimeOut,
            Assert.Single(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>()).Outcome);
        Assert.Equal(IssueOutcome.QuestTimeOut,
            Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Owner.Call(() =>
        {
            Assert.True(quest.IsFinalized);
            Assert.Null(Campaign.Current.GameMenuManager.NextLocation);
            Assert.Equal("0dlDkkJV", quest.JournalEntries.Last().LogText.GetID());
        });
        foreach (var instance in Instances)
            instance.Call(() => Assert.Equal(40f, instance.GetRegisteredObject<Town>(townId).Security));
    }
}
