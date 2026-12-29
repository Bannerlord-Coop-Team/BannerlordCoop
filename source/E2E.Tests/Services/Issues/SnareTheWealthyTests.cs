using Common.Network;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.SnareTheWealthy;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
using Helpers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit.Abstractions;
using Choice = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest.SnareTheWealthyQuestChoice;
using Issue = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssue;
using Quest = SandBox.Issues.SnareTheWealthyIssueBehavior.SnareTheWealthyIssueQuest;
using static GameInterface.Services.Issues.Quests.SnareTheWealthy.SnareTheWealthyAction;
using static TaleWorlds.Core.BattleSideEnum;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercises the two server parties, the owner's village conversation and the battle creation request.</summary>
public class SnareTheWealthyTests : MapEventTestBase
{
    private readonly QuestScenario scenario;
    private readonly string merchantId;
    private readonly string caravanId;
    private readonly string gangId;
    private readonly Quest mirror;
    private readonly Quest local;
    private EnvironmentInstance Owner => scenario.ClientA;

    public SnareTheWealthyTests(ITestOutputHelper output) : base(output)
    {
        merchantId = TestEnvironment.CreateRegisteredObject<Hero>();
        caravanId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        gangId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var villageId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var componentId = TestEnvironment.CreateRegisteredObject<Village>();
        var townId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var townComponentId = TestEnvironment.CreateRegisteredObject<Town>();
        scenario = new QuestScenario(TestEnvironment, (instance, giver) =>
        {
            var town = instance.GetRegisteredObject<Settlement>(townId);
            town.SetSettlementComponent(instance.GetRegisteredObject<Town>(townComponentId));
            var merchant = instance.GetRegisteredObject<Hero>(merchantId);
            giver.Occupation = Occupation.GangLeader;
            merchant.Occupation = Occupation.Merchant;
            giver.Clan = merchant.Clan = null;
            giver.StayingInSettlement = merchant.StayingInSettlement = town;
            return new Issue(giver, merchant.CharacterObject);
        });

        // The headless map has no nearest town. Supply its bound village after the real constructor runs.
        using var target = new MethodCallRecorder(AccessTools.Method(typeof(Quest), nameof(Quest.GetTargetSettlement)));
        Quest Attach(EnvironmentInstance instance) => (Quest)scenario.AttachQuest(instance, giver =>
        {
            Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
            Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
            var village = instance.GetRegisteredObject<Settlement>(villageId);
            village.SetSettlementComponent(instance.GetRegisteredObject<Village>(componentId));
            village.Village.Bound = instance.GetRegisteredObject<Settlement>(townId);
            var hero = instance.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var other = instance.GetRegisteredObject<Hero>(scenario.OtherHeroId);
            hero.Clan.SetLeader(hero);
            other.Clan.SetLeader(other);
            if (instance == Owner)
            {
                Game.Current.PlayerTroop = hero.CharacterObject;
                Campaign.Current.MainParty = hero.PartyBelongedTo;
                Campaign.Current.PlayerDefaultFaction = hero.Clan;
            }
            Assert.True(instance.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            return new Quest("snare", giver, instance.GetRegisteredObject<Hero>(merchantId).CharacterObject,
                0.1f, CampaignTime.DaysFromNow(10)) { _targetSettlement = village };
        });

        mirror = Attach(Server);
        local = Attach(Owner);
        Owner.Call(() => local.StartQuest());
        Server.Call(() =>
        {
            mirror._caravanParty = Server.GetRegisteredObject<MobileParty>(caravanId);
            mirror._gangParty = Server.GetRegisteredObject<MobileParty>(gangId);
            mirror._caravanParty.SetPartyUsedByQuest(true);
            mirror._gangParty.SetPartyUsedByQuest(true);
            Server.Resolve<ISnareTheWealthyWorldEventService>().TrackParties(mirror);
        });
    }

    [Fact]
    public void OnlyTheOwnerReceivesBothPartiesAndTracksTheCaravanWithOneMerchantLog()
    {
        Server.Call(() => mirror._journalEntries.Add(new JournalLog(CampaignTime.Now, mirror.TalkedToMerchantLogText)));
        // Reopening the merchant dialogue resends the same parties and journal.
        SendAction(HireEscort);
        SendAction(HireEscort);

        Owner.Call(() =>
        {
            Assert.Same(Owner.GetRegisteredObject<MobileParty>(caravanId), local._caravanParty);
            Assert.Same(Owner.GetRegisteredObject<MobileParty>(gangId), local._gangParty);
            Assert.True(local.IsTracked(local._caravanParty));
            Assert.True(local.IsTracked(local._targetSettlement));
            Assert.Equal("N1ZiaLRL", Assert.Single(local.JournalEntries).LogText.GetID());
        });
        Assert.Empty(scenario.ClientB.InternalMessages.GetMessages<NetworkSnareTheWealthyParties>());
    }

    [Fact]
    public void ApprovedVillageEntryStopsFollowingThePartyBeforeOpeningTheAmbush()
    {
        SendAction(HireEscort);
        Owner.Call(() =>
        {
            using var approvedEntry = new AllowedThread();
            var party = MobileParty.MainParty;
            party.CurrentSettlement = local._targetSettlement;
            party.SetMoveEscortParty(local._caravanParty, MobileParty.NavigationType.Default, false);
            party.SetNavigationModeParty(local._caravanParty);
            Assert.Same(local._caravanParty, party.MoveTargetParty);

            Assert.True(Owner.Resolve<SnareTheWealthyEncounterHandler>().BeginConversation(local, MeetGang));

            Assert.Equal(AiBehavior.Hold, party.DefaultBehavior);
            Assert.Equal(MoveModeType.Hold, party.PartyMoveMode);
            Assert.Null(party.MoveTargetParty);
        }, WithoutNetworkDelivery());
    }

    [Fact]
    public void AbortedRegistrationRestoresBothClansAndLetsTheOwnerChooseAgain()
    {
        WithBanditClan(_ =>
        {
            var caravanClan = mirror._caravanParty.ActualClan;
            var gangClan = mirror._gangParty.ActualClan;
            var harmony = new Harmony($"snare-abort-{Guid.NewGuid()}");
            try
            {
                harmony.Patch(AccessTools.Method(typeof(MapEventInitializationBarrier), nameof(MapEventInitializationBarrier.CommitServer)),
                    prefix: new HarmonyMethod(typeof(SnareTheWealthyTests), nameof(AbortRegistration)));
                var rejected = RequestBattle(SideWithGang, caravanId);
                Assert.Equal(MapEventCreationOutcome.Rejected, rejected.Outcome);
                Assert.Null(rejected.MapEventId);
                Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventInitialized>()).IsTerminal);
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
            }

            Server.Call(() =>
            {
                Assert.Equal(Choice.None, mirror._playerChoice);
                Assert.False(mirror._canEncounterConversationStart);
                Assert.Same(caravanClan, mirror._caravanParty.ActualClan);
                Assert.Same(gangClan, mirror._gangParty.ActualClan);
                Assert.Null(mirror._caravanParty.MapEvent);
                Assert.Null(mirror._gangParty.MapEvent);
            });
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
            Assert.Equal(MapEventCreationOutcome.Created, RequestBattle(SideWithCaravan, gangId).Outcome);
            Assert.Equal(Choice.SidedWithCaravan, mirror._playerChoice);
        });
    }

    [Theory]
    [InlineData(SideWithGang, Attacker, Defender, false, IssueOutcome.QuestSuccess, 1300, 5, -10)]
    [InlineData(SideWithCaravan, Defender, Attacker, false, IssueOutcome.QuestBetrayal, 520, -10, 5)]
    [InlineData(BetrayBoth, Attacker, Attacker, false, IssueOutcome.QuestBetrayal, 0, -15, -20)]
    [InlineData(SideWithGang, Attacker, Defender, true, IssueOutcome.QuestFail, 0, -10, -10)]
    public void AmbushUsesTheChosenSidesAndPaysOnlyTheOwner(SnareTheWealthyAction action,
        BattleSideEnum caravanSide, BattleSideEnum gangSide, bool retreat, IssueOutcome outcome,
        int gold, int giverRelation, int merchantRelation)
    {
        WithBanditClan(bandits =>
        {
            var caravan = mirror._caravanParty;
            var gang = mirror._gangParty;
            var reply = RequestBattle(action, action == SideWithGang ? caravanId : gangId);
            Assert.Equal(MapEventCreationOutcome.Created, reply.Outcome);
            // Keep ordinary battle loot out of the quest payout.
            using var loot = new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(MapEvent), nameof(MapEvent.OnBattleWon)));
            Server.Call(() =>
            {
                var battle = Server.GetRegisteredObject<MapEvent>(reply.MapEventId);
                var hero = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
                var other = Server.GetRegisteredObject<Hero>(scenario.OtherHeroId);
                var giver = mirror.QuestGiver;
                var merchant = Server.GetRegisteredObject<Hero>(merchantId);
                Assert.Same(battle.DefenderSide, hero.PartyBelongedTo.MapEventSide);
                Assert.Same(battle.GetMapEventSide(caravanSide), caravan.MapEventSide);
                Assert.Same(battle.GetMapEventSide(gangSide), gang.MapEventSide);
                Assert.Same(caravanSide == Attacker ? bandits : caravan.Owner.SupporterOf, caravan.ActualClan);
                Assert.Same(gangSide == Attacker ? bandits : giver.SupporterOf, gang.ActualClan);

                var before = hero.Gold;
                var otherGold = other.Gold;
                var beforeGiver = hero.GetRelation(giver);
                var beforeMerchant = hero.GetRelation(merchant);
                var otherGiver = other.GetRelation(giver);
                var otherMerchant = other.GetRelation(merchant);
                if (retreat)
                    Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(battle, hero.PartyBelongedTo.Party);
                else if (action != BetrayBoth)
                    (action == SideWithGang ? gang : caravan).MemberRoster.Clear();

                battle.BattleState = BattleState.DefenderVictory;
                battle.FinalizeEvent();

                Assert.Equal(before + gold, hero.Gold);
                Assert.Equal(beforeGiver + giverRelation, hero.GetRelation(giver));
                Assert.Equal(beforeMerchant + merchantRelation, hero.GetRelation(merchant));
                Assert.Equal(otherGold, other.Gold);
                Assert.Equal(otherGiver, other.GetRelation(giver));
                Assert.Equal(otherMerchant, other.GetRelation(merchant));
            }, MapEventDisabledMethods.Append(AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize))));
            Server.PumpGameThread();
            Assert.Equal(outcome, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
            Assert.False(caravan.IsActive);
            Assert.False(gang.IsActive);
        });
    }

    private void SendAction(SnareTheWealthyAction action) => Owner.Call(() => Owner.Resolve<INetwork>().SendAll(
        new RequestSnareTheWealthyAction(scenario.NotableId, QuestScenario.IssueId, action)));

    private NetworkMapEventCreated RequestBattle(SnareTheWealthyAction action, string attackerId)
    {
        Server.Call(() => mirror._canEncounterConversationStart = true);
        Server.NetworkSentMessages.Clear();
        SendAction(action);
        Owner.Call(() =>
        {
            Assert.True(Owner.ObjectManager.TryGetId(Owner.GetRegisteredObject<MobileParty>(attackerId).Party, out var attacker));
            Assert.True(Owner.ObjectManager.TryGetId(MobileParty.MainParty.Party, out var defender));
            Owner.Resolve<INetwork>().SendAll(new NetworkRequestCreateMapEvent(
                Guid.NewGuid().ToString(), attacker, defender, default, null));
        }, MapEventDisabledMethods);
        return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkMapEventCreated>());
    }

    private void WithBanditClan(Action<Clan> run)
    {
        var clanId = TestEnvironment.CreateRegisteredObject<Clan>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        SeedPartyTroopOnAll(scenario.OwnerPartyId, troopId, 20);
        SeedPartyTroopOnAll(caravanId, troopId, 10);
        SeedPartyTroopOnAll(gangId, troopId, 10);
        var bandits = Server.GetRegisteredObject<Clan>(clanId);
        Server.Call(() =>
        {
            using var setup = new AllowedThread();
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.SetSettlementComponent(hideout);
            Campaign.Current._hideouts = new MBList<Hideout> { hideout };
            settlement.Culture = bandits.Culture = mirror.QuestGiver.Culture;
            bandits.IsBanditFaction = true;
            Campaign.Current.CampaignObjectManager.AddClan(bandits);
            var playerClan = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId).Clan;
            playerClan.Culture = mirror.QuestGiver.Culture;
            mirror.QuestGiver.SupporterOf = playerClan;
            mirror._caravanParty.Owner.SupporterOf = playerClan;
        });

        // The harness has no navigation mesh for the closest-hideout distance query.
        var harmony = new Harmony($"snare-hideout-{Guid.NewGuid()}");
        try
        {
            harmony.Patch(AccessTools.Method(typeof(SettlementHelper), nameof(SettlementHelper.FindNearestHideoutToMobileParty)),
                prefix: new HarmonyMethod(typeof(SnareTheWealthyTests), nameof(FindHideout)));
            run(bandits);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool FindHideout(ref Hideout __result)
    {
        __result = Hideout.All.Single();
        return false;
    }

    private static void AbortRegistration(MapEventInitializationBarrier __instance, MapEvent mapEvent) =>
        __instance.AbortServer(mapEvent);
}
