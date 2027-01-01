using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Services.MobileParties.Messages;
using GameInterface.CoopSessionData;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.Issues.Framework.AcceptCoordination;
using GameInterface.Services.Issues.Framework.Finalization;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.ArmyOfPoachers;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Heroes.Patches;
using GameInterface.Services.Party.Messages;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using LiteNetLib;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Encyclopedia;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.LogEntries;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;
using Issue = TaleWorlds.CampaignSystem.Issues.MerchantArmyOfPoachersIssueBehavior.MerchantArmyOfPoachersIssue;
using MissionState = TaleWorlds.MountAndBlade.MissionState;
using Quest = TaleWorlds.CampaignSystem.Issues.MerchantArmyOfPoachersIssueBehavior.MerchantArmyOfPoachersIssueQuest;

namespace E2E.Tests.Services.Issues;

public class ArmyOfPoachersTests : IDisposable
{
    private readonly E2ETestEnvironment environment;
    private readonly QuestScenario scenario;
    private readonly string villageId;
    private readonly string townId;
    private readonly string poachersId;
    private readonly string townComponentId;
    private readonly string villageComponentId;
    private readonly string menId;
    private readonly Player playerA;
    private readonly Player playerB;
    private EnvironmentInstance Server => scenario.Server;
    private EnvironmentInstance Owner => scenario.ClientA;
    private EnvironmentInstance Other => scenario.ClientB;
    private EnvironmentInstance[] Instances => new[] { Server, Owner, Other };

    public ArmyOfPoachersTests(ITestOutputHelper output)
    {
        environment = new E2ETestEnvironment(output);
        villageId = environment.CreateRegisteredObject<Settlement>();
        townId = environment.CreateRegisteredObject<Settlement>();
        poachersId = environment.CreateRegisteredObject<MobileParty>();
        townComponentId = environment.CreateRegisteredObject<Town>();
        villageComponentId = environment.CreateRegisteredObject<Village>();
        menId = environment.CreateRegisteredObject<CharacterObject>();
        scenario = new QuestScenario(environment, CreateIssue);
        Player a = null!;
        Player b = null!;
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(QuestScenario.ControllerA, out a));
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer(QuestScenario.ControllerB, out b));
        });
        playerA = a;
        playerB = b;

        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    foreach (var player in new[] { playerA, playerB })
                    {
                        var hero = Get<Hero>(instance, player.HeroId);
                        var party = Get<MobileParty>(instance, player.MobilePartyId);
                        hero.PartyBelongedTo = party;
                        hero.Clan.SetLeader(hero);
                        hero.HitPoints = hero.MaxHitPoints;
                        hero.ChangeHeroGold(1000 - hero.Gold);
                        party.CurrentSettlement = Get<Settlement>(instance, villageId);
                        party.IsActive = true;
                        party.MemberRoster.AddToCounts(Get<CharacterObject>(instance, menId), 20);
                    }

                    var giver = Get<Hero>(instance, scenario.NotableId);
                    giver.Clan = Get<Hero>(instance, playerA.HeroId).Clan;
                    giver.CurrentSettlement.Town.OwnerClan = giver.Clan;
                    var poachers = Get<MobileParty>(instance, poachersId);
                    poachers.CurrentSettlement = Get<Settlement>(instance, villageId);
                    poachers.IsActive = true;
                }
            });
        }
    }

    public void Dispose() => environment.Dispose();

    [Fact]
    public void AcceptStartsOnlyTheOwnersRealQuest()
    {
        Accept();

        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
        Owner.Call(() => Assert.Contains(QuestOf(Owner), Campaign.Current.QuestManager.Quests));
        Server.Call(() => Assert.DoesNotContain(QuestOf(Server), Campaign.Current.QuestManager.Quests));
        Other.Call(() => Assert.Null(IssueOf(Other).IssueQuest));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAccepted>());
    }

    [Fact]
    public void CreatePoachersParty_ObserverSeesDisabledAiOnTheNewParty()
    {
        Accept();
        var banditClanId = environment.CreateRegisteredObject<Clan>();
        var troopId = environment.CreateRegisteredObject<CharacterObject>();
        string? partyId = null;
        string? aiId = null;
        Server.Call(() =>
        {
            SetUpPoacherHideout(banditClanId, troopId);

            // The test campaign has no navigation mesh. Leave the quest's party creation and AI calls intact.
            var harmony = new Harmony($"poachers-hideout-{Guid.NewGuid()}");
            harmony.Patch(AccessTools.Method(typeof(SettlementHelper), nameof(SettlementHelper.FindNearestHideoutToMobileParty)),
                prefix: new HarmonyMethod(typeof(ArmyOfPoachersTests), nameof(FindPoacherHideout)));
            try
            {
                using var owner = new MainHeroSubstitutionScope(Get<Hero>(Server, playerA.HeroId),
                    Get<MobileParty>(Server, playerA.MobilePartyId));
                var quest = QuestOf(Server);
                Assert.Null(quest._poachersParty);
                quest.CreatePoachersParty();

                var party = quest._poachersParty;
                Assert.True(party.Ai.IsDisabled);
                Assert.True(Server.ObjectManager.TryGetId(party, out partyId));
                Assert.True(Server.ObjectManager.TryGetId(party.Ai, out aiId));
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
            }
        });

        environment.PumpAndFlush();
        Other.Call(() =>
        {
            var party = Get<MobileParty>(Other, partyId!);
            Assert.Same(Get<MobilePartyAi>(Other, aiId!), party.Ai);
            Assert.True(party.Ai.IsDisabled);
        });
    }

    private void SetUpPoacherHideout(string banditClanId, string troopId)
    {
        using (new AllowedThread())
        {
            var troop = Get<CharacterObject>(Server, troopId);
            troop.StringId = "poacher";
            Campaign.Current._characters = new MBList<CharacterObject> { troop };
            MBObjectManager.Instance.RegisterPresumedObject(new ItemObject("leather"));

            var bandits = Get<Clan>(Server, banditClanId);
            bandits.IsBanditFaction = true;
            bandits.Culture = troop.Culture;
            Campaign.Current.CampaignObjectManager.AddClan(bandits);
            var hideout = GameObjectCreator.CreateInitializedObject<Hideout>();
            var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
            settlement.Culture = bandits.Culture;
            settlement.SetSettlementComponent(hideout);
            Campaign.Current._hideouts = new MBList<Hideout> { hideout };
        }
    }

    private static bool FindPoacherHideout(ref Hideout __result)
    {
        __result = Hideout.All.Single();
        return false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackIsOfferedOnlyWhileThePoachersPartyIsUnavailable(bool partyAnnounced)
    {
        Accept();
        if (partyAnnounced) AttachParty();
        Owner.Call(() => Assert.Equal(!partyAnnounced,
            new MerchantArmyOfPoachersIssueBehavior().poachers_menu_back_condition(null)));
    }

    [Fact]
    public void BackingOutOfThePoachersMenuLeavesTheVillage()
    {
        Accept();
        scenario.OpenVillageMenu("army_of_poachers_village");
        Owner.Call(() => new MerchantArmyOfPoachersIssueBehavior().poachers_menu_back_consequence(null));
        scenario.AssertOwnerLeftVillage();
    }

    [Fact]
    public void CreationCaptureKeepsTheServersVillage()
    {
        byte[] captured = null!;
        Server.Call(() => captured = Descriptor(Server).CreationCaptureStrategy.Capture(IssueOf(Server)));
        Owner.Call(() =>
        {
            using (new AllowedThread())
            {
                var rebuilt = (Issue)Descriptor(Owner).CreationCaptureStrategy.CreateIssue(Get<Hero>(Owner, scenario.NotableId), captured);
                Assert.Same(Get<Settlement>(Owner, villageId).Village, rebuilt._questVillage);
            }
        });
    }

    [Fact]
    public void RaidedVillageRefusesAcceptanceOnTheServer()
    {
        Server.Call(() => Get<Settlement>(Server, villageId).Village.VillageState = Village.VillageStates.Looted);

        scenario.Accept(Owner);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkQuestSolutionAcceptRejected>());
        Server.Call(() => Assert.True(IssueOf(Server).IsOngoingWithoutQuest));
    }

    [Theory]
    [InlineData((byte)ArmyOfPoachersBranch.Agreement, true, -5f, 50f)]
    [InlineData((byte)ArmyOfPoachersBranch.LeavePoachersAlone, false, -5f, -30f)]
    public void DialogueRunsConsequencesOnceForTheOwner(byte branch, bool rewarded, float securityChange, float prosperityChange)
    {
        Accept();
        AttachParty();
        var quest = QuestOf(Owner);
        Owner.Call(() =>
        {
            if ((ArmyOfPoachersBranch)branch == ArmyOfPoachersBranch.Agreement)
                quest.QuestSuccessPlayerComesToAnAgreementWithPoachers();
            else
                quest.QuestFailedAfterTalkingWithPoachers();
        });

        AssertOutcome(rewarded, securityChange, prosperityChange);
        environment.PumpAndFlush();
        Other.Call(() => Assert.Equal(1000 + prosperityChange, Get<Town>(Other, townComponentId).Prosperity));
        Owner.Call(() => Owner.Resolve<INetwork>().SendAll(new RequestQuestBranch(scenario.NotableId, QuestScenario.IssueId, branch)));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Owner.Call(() => Assert.Equal(2, quest.JournalEntries.Count));
    }

    [Fact]
    public void LeaveAloneChangesOnlyTheOwnersTraitXp()
    {
        foreach (var instance in Instances)
            instance.Call(() =>
            {
                foreach (var trait in new[] { DefaultTraits.Honor, DefaultTraits.Mercy })
                {
                    var id = "poachers_" + trait.StringId;
                    var handle = instance.Resolve<TestNetworkRouter>().GetOrCreateFixtureHandle(id);
                    Assert.True(instance.ObjectManager.AddExisting(id, trait, handle));
                }
                Campaign.Current.PlayerTraitDeveloper = new PropertyOwner<PropertyObject>();
            });
        Accept();
        AttachParty();
        Server.Call(() =>
        {
            var xp = Server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
            foreach (var player in new[] { playerA, playerB })
                xp[player.HeroId] = new Dictionary<string, int> { ["poachers_Honor"] = 100, ["poachers_Mercy"] = 100 };
        });

        Owner.Call(() => QuestOf(Owner).QuestFailedAfterTalkingWithPoachers());

        Server.Call(() =>
        {
            var xp = Server.Resolve<ICoopSessionProvider>().CoopSession.PlayerTraitData.PlayerTraitXp;
            Assert.Equal(50, xp[playerA.HeroId]["poachers_" + DefaultTraits.Honor.StringId]);
            Assert.Equal(120, xp[playerA.HeroId]["poachers_" + DefaultTraits.Mercy.StringId]);
            Assert.All(xp[playerB.HeroId].Values, value => Assert.Equal(100, value));
            Assert.All(new[] { DefaultTraits.Honor, DefaultTraits.Mercy }, trait => Assert.Equal(0, Campaign.Current.PlayerTraitDeveloper.GetPropertyValue(trait)));
        });
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Theory]
    [InlineData((byte)ArmyOfPoachersBranch.Agreement)]
    [InlineData((byte)ArmyOfPoachersBranch.LeavePoachersAlone)]
    public void AnotherPlayersDialogueCannotFinishTheQuest(byte branch)
    {
        Accept();
        AttachParty();
        Other.Call(() => Other.Resolve<INetwork>().SendAll(new RequestQuestBranch(scenario.NotableId, QuestScenario.IssueId, branch)));

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
        Assert.True(QuestOf(Server).IsOngoing);
    }

    [Fact]
    public void LateAgreementAfterLeavingTheVillageDoesNotPay()
    {
        Accept();
        AttachParty();
        Server.Call(() => Get<MobileParty>(Server, playerA.MobilePartyId).CurrentSettlement = null);
        Owner.Call(() => QuestOf(Owner).QuestSuccessPlayerComesToAnAgreementWithPoachers());

        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Fact]
    public void TimeoutRunsPenaltyOnTheServerAndReplaysWithoutRepeatingIt()
    {
        Accept();
        var quest = QuestOf(Owner);
        scenario.ExpireQuest(Owner);
        Owner.Call(() => quest.CompleteQuestWithTimeOut());

        AssertOutcome(false, -5f, -30f);
        Assert.Equal(IssueOutcome.QuestTimeOut, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        // The replay only ends the owner's quest, the penalty and its log came from the server
        Owner.Call(() =>
        {
            Assert.Equal(0, quest.RelationshipChangeWithQuestGiver);
            Assert.Equal(2, quest.JournalEntries.Count);
        });
    }

    [Fact]
    public void ACaptiveOwnerIsReleasedOnlyAfterTheirScopeEnds()
    {
        Accept();
        var captorId = environment.CreateRegisteredObject<MobileParty>();
        Hero owner = null!;
        Server.Call(() =>
        {
            owner = Get<Hero>(Server, playerA.HeroId);
            MakePrisoner(owner, Get<MobileParty>(Server, captorId).Party);
        });

        scenario.ExpireQuest(Owner);
        WithRecordedReleases(() =>
        {
            Owner.Call(() => QuestOf(Owner).CompleteQuestWithTimeOut());
            Assert.Empty(releases);

            Server.PumpGameThread();
            var release = Assert.Single(releases);
            Assert.Same(owner, release.Prisoner);
            // Inside the owner's scope the server would take the owner for its own main hero and grant captivity XP
            Assert.NotSame(owner.CharacterObject, release.PlayerTroop);
        });
    }

    [Fact]
    public void OwnerTakenByThePoachersIsReleasedOutsideTheirScopeBeforeTheQuestFails()
    {
        Accept();
        AttachParty();
        Hero owner = null!;

        WithRecordedReleases(() =>
        {
            Server.Call(() =>
            {
                owner = Get<Hero>(Server, playerA.HeroId);
                var poachers = Get<MobileParty>(Server, poachersId);
                var battle = MapEventBattleFactory.CreateMapEvent(owner.PartyBelongedTo.Party, poachers.Party, default);
                Assert.NotNull(battle);
                // The server takes a defeated player prisoner when it applies the battle's result
                MakePrisoner(owner, poachers.Party);
                battle.BattleState = BattleState.DefenderVictory;
                battle.FinalizeEvent();
            }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });

            var release = Assert.Single(releases);
            Assert.Same(owner, release.Prisoner);
            Assert.NotSame(owner.CharacterObject, release.PlayerTroop);
        });
        AssertOutcome(false, -5, -30);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefeatReleasesTheOwnerFromACaptorWhoJoinedTheBattle(bool captorJoined)
    {
        Accept();
        AttachParty();
        var captorId = environment.CreateRegisteredObject<MobileParty>();
        WithRecordedReleases(() =>
        {
            Server.Call(() =>
            {
                var owner = Get<Hero>(Server, playerA.HeroId);
                var poachers = Get<MobileParty>(Server, poachersId);
                var captor = Get<MobileParty>(Server, captorId);
                var battle = MapEventBattleFactory.CreateMapEvent(owner.PartyBelongedTo.Party, poachers.Party, default);
                Assert.NotNull(battle);
                if (captorJoined) captor.Party.MapEventSide = battle.DefenderSide;
                MakePrisoner(owner, captor.Party);
                battle.BattleState = BattleState.DefenderVictory;
                battle.FinalizeEvent();
                Assert.True(owner.IsPrisoner);
            }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });

            Assert.Empty(releases);
            Server.PumpGameThread();
            var release = Assert.Single(releases);
            Assert.NotSame(release.Prisoner.CharacterObject, release.PlayerTroop);
        });
        AssertOutcome(false, -5, -30);
    }

    [Fact]
    public void TheOwnerLeavingRemovesThePoachersOfTheDismissedQuest()
    {
        Accept();
        AttachParty();
        MobileParty poachers = null!;

        Server.Call(() =>
        {
            poachers = Get<MobileParty>(Server, poachersId);
            Server.Resolve<IPlayerManager>().ClearPeer(Owner.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new PlayerDisconnected(Owner.NetPeer, default(DisconnectInfo)));
        });

        Server.Call(() =>
        {
            Assert.Null(IssueOf(Server));
            Assert.False(poachers.IsActive);
        });
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartyAnnouncementIsBoundToTheIssueAndAcceptingPlayer(bool stale)
    {
        Accept();
        Server.Call(() => Server.Resolve<INetwork>().SendAll(new NetworkPoachersPartyCreated(scenario.NotableId,
            stale ? "issue_old" : QuestScenario.IssueId, QuestScenario.ControllerA, poachersId)));

        Owner.Call(() => Assert.Equal(stale, QuestOf(Owner)._poachersParty == null));
        Other.Call(() => Assert.Null(IssueOf(Other).IssueQuest));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VillageBattleAllowsPlayersOnEitherSideButRequiresTheQuestVillage(bool reversed)
    {
        Accept();
        AttachParty();
        Server.Call(() =>
        {
            var player = Get<MobileParty>(Server, playerA.MobilePartyId);
            var poachers = Get<MobileParty>(Server, poachersId);
            Assert.True(reversed ? MapEventBattleFactory.CanCreateMapEvent(player.Party, poachers.Party, default) :
                MapEventBattleFactory.CanCreateMapEvent(poachers.Party, player.Party, default));
            var otherPlayer = Get<MobileParty>(Server, playerB.MobilePartyId);
            Assert.True(MapEventBattleFactory.CanCreateMapEvent(otherPlayer.Party, poachers.Party, default));
            otherPlayer.CurrentSettlement = null;
            Assert.False(MapEventBattleFactory.CanCreateMapEvent(otherPlayer.Party, poachers.Party, default));
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void BattleResultsUseTheActualOwnerAndParty(bool ownerInBattle, bool poachersLose)
    {
        Accept();
        AttachParty();
        Server.Call(() =>
        {
            var player = Get<MobileParty>(Server, ownerInBattle ? playerA.MobilePartyId : playerB.MobilePartyId);
            var poachers = Get<MobileParty>(Server, poachersId);
            var battle = MapEventBattleFactory.CreateMapEvent(player.Party, poachers.Party, default);
            Assert.NotNull(battle);
            battle.BattleState = poachersLose ? BattleState.AttackerVictory : BattleState.DefenderVictory;
            battle.FinalizeEvent();
        }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });

        if (ownerInBattle)
            AssertOutcome(poachersLose, poachersLose ? 0 : -5, poachersLose ? 50 : -30);
        else if (poachersLose)
            Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        else
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Fact]
    public void VictoryWhileTheScoreboardIsOpenKeepsTheResultsThenLeavesTheVillage()
    {
        Accept();
        AttachParty();
        scenario.OpenVillageMenu("army_of_poachers_village");
        Server.Call(() => MapEventBattleFactory.CreateMapEvent(Get<MobileParty>(Server, poachersId).Party,
            Get<MobileParty>(Server, playerA.MobilePartyId).Party, default));

        Owner.Call(() =>
        {
            var (encounter, battle) = JoinVillageBattle();
            var previousMission = MissionState.Current;
            try
            {
                MissionState.Current = ObjectHelper.SkipConstructor<MissionState>();
                WinVillageBattle();

                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
                Server.Call(() => Assert.True(Server.Resolve<PostBattleScreens>().IsInScreens(Get<MobileParty>(Server, playerA.MobilePartyId))));
                Assert.DoesNotContain(Campaign.Current.QuestManager.Quests, quest => quest is Quest);
                Assert.DoesNotContain(battle, Campaign.Current.MapEventManager.MapEvents);
                Assert.Same(battle, MobileParty.MainParty.MapEvent);
                Assert.Same(encounter, PlayerEncounter.Current);
                Assert.Equal(PlayerEncounterState.CaptureHeroes, encounter.EncounterState);
                Assert.Empty(Owner.NetworkSentMessages.GetMessages<NetworkRequestEndSettlementEncounter>());
            }
            finally
            {
                MissionState.Current = previousMission;
            }

            var map = Assert.IsType<MapState>(Game.Current.GameStateManager.ActiveState);
            map.OnMapModeTick(0.1f);
            Assert.Null(MobileParty.MainParty.MapEvent);
            Assert.Equal(PlayerEncounterState.End, encounter.EncounterState);
        }, new[]
        {
            AccessTools.Method(typeof(Campaign), nameof(Campaign.RealTick)),
            AccessTools.Method(typeof(Campaign), nameof(Campaign.Tick)),
        });
        scenario.AssertOwnerLeftVillage();
        Server.Call(() => Assert.False(Server.Resolve<PostBattleScreens>().IsInScreens(Get<MobileParty>(Server, playerA.MobilePartyId))));
    }

    [Fact]
    public void AnotherPartyDefeatingThePoachersCancelsTheQuestWhenTheCaptiveOwnersPartyIsMissing()
    {
        Accept();
        AttachParty();
        Hero owner = null!;
        Server.Call(() =>
        {
            owner = Get<Hero>(Server, playerA.HeroId);
            var other = Get<MobileParty>(Server, playerB.MobilePartyId);
            var poachers = Get<MobileParty>(Server, poachersId);
            var battle = MapEventBattleFactory.CreateMapEvent(other.Party, poachers.Party, default);
            Assert.NotNull(battle);
            battle.BattleState = BattleState.AttackerVictory;

            QuestScenario.CaptureOwner(Server, owner, other, partyRegistered: false);
            using (new MainHeroSubstitutionScope(Get<Hero>(Server, playerB.HeroId), other))
                battle.FinalizeEvent();
        }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });

        WithRecordedReleases(() =>
        {
            Server.PumpGameThread();
            var release = Assert.Single(releases);
            Assert.Same(owner, release.Prisoner);
        });
        Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
    }

    // v1.5.7 StartQuestBattle opens the village center with the "land_raid" scene level (v1.4.8 passed none).
    [Fact]
    public void BattleMissionUsesTheVillageCenterWithTheRaidSceneLevel()
    {
        Accept();
        AttachParty();
        Server.Call(() =>
        {
            var player = Get<MobileParty>(Server, playerA.MobilePartyId);
            var poachers = Get<MobileParty>(Server, poachersId);
            var village = Get<Settlement>(Server, villageId);
            var locations = new LocationComplex();
            locations._locations.Add("village_center", new Location("village_center", new TextObject("Village center"),
                new TextObject("Village center"), 0, false, false, "true", "true", "true", "true",
                new[] { "", "test_village_center", "", "" }, locations));
            village.LocationComplex = locations;
            var battle = MapEventBattleFactory.CreateMapEvent(player.Party, poachers.Party, default);
            var initializer = new PoachersBattleMissionInitializer();
            Assert.True(initializer.CanHandle(battle));

            var record = initializer.Create(battle, 7, default);

            Assert.Equal("test_village_center", record.SceneName);
            Assert.Equal("land_raid", record.SceneLevels);
        });
    }

    [Fact]
    public void TwoPlayersCanAcceptSeparateCopiesButOnePlayerCannotTakeBoth()
    {
        Accept();
        var giverId = environment.CreateRegisteredObject<Hero>();
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    var giver = Get<Hero>(instance, giverId);
                    giver.StayingInSettlement = Get<Settlement>(instance, townId);
                    giver.Clan = Get<Hero>(instance, playerA.HeroId).Clan;
                    var issue = new Issue(giver, Get<Settlement>(instance, villageId).Village);
                    issue.StringId = "issue_second_poachers";
                    Campaign.Current.IssueManager._issues.Add(giver, issue);
                    giver.OnIssueCreatedForHero(issue);
                }
            });
        }

        Server.Call(() =>
        {
            var issue = Get<Hero>(Server, giverId).Issue;
            Assert.False(Server.Resolve<IIssueAcceptPreconditions>().CanTake(issue, Get<Hero>(Server, playerA.HeroId), QuestScenario.ControllerA));
            Assert.True(Server.Resolve<IIssueAcceptPreconditions>().CanTake(issue, Get<Hero>(Server, playerB.HeroId), QuestScenario.ControllerB));
        });
        Other.Call(() =>
        {
            Game.Current.PlayerTroop = Get<Hero>(Other, playerB.HeroId).CharacterObject;
            Get<Hero>(Other, giverId).Issue.StartIssueWithQuest();
        });
        Server.Call(() => Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TryGetOwner(giverId, "issue_second_poachers", out var owner) && owner == QuestScenario.ControllerB));
    }

    [Fact]
    public void CaptivityProtectionAppliesOnlyToTheOwnerInTheQuestBattle()
    {
        Accept();
        Server.Call(() =>
        {
            QuestOf(Server)._isReadyToBeFinalized = true;
            var ownerCanBeCaptured = true;
            var otherCanBeCaptured = true;
            CampaignEventDispatcher.Instance.CanHeroBecomePrisoner(Get<Hero>(Server, playerA.HeroId), ref ownerCanBeCaptured);
            CampaignEventDispatcher.Instance.CanHeroBecomePrisoner(Get<Hero>(Server, playerB.HeroId), ref otherCanBeCaptured);
            Assert.False(ownerCanBeCaptured);
            Assert.True(otherCanBeCaptured);
        });
    }

    [Theory]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByPlayerHostility, IssueOutcome.QuestFail)]
    [InlineData(DeclareWarAction.DeclareWarDetail.CausedByRebellion, IssueOutcome.QuestCancel)]
    public void WarEndsTheQuestForTheVanillaReasonAndTheOwnerLeavesTheVillage(
        DeclareWarAction.DeclareWarDetail detail, IssueOutcome expected)
    {
        Accept();
        scenario.OpenVillageMenu("army_of_poachers_village");
        var enemyClanId = environment.CreateRegisteredObject<Clan>();
        Server.Call(() =>
        {
            var enemyClan = Get<Clan>(Server, enemyClanId);
            using (new AllowedThread())
            {
                Get<Hero>(Server, scenario.NotableId).Clan = enemyClan;
                Get<Settlement>(Server, townId).Town.OwnerClan = enemyClan;
            }
            DeclareWarAction.ApplyInternal(enemyClan, Get<Hero>(Server, playerA.HeroId).MapFaction, detail);
        });

        Assert.Equal(expected, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Assert.Empty(Owner.NetworkSentMessages.GetMessages<RequestQuestOutcome>());
        scenario.AssertOwnerLeftVillage();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    // v1.5.7 cancels the quest when its village is raided (QuestCanceledTargetVillageRaided); v1.4.8 failed it.
    public void OnlyARaidAtTheSelectedVillageCancelsTheQuest(bool selectedVillage)
    {
        Accept();
        Server.Call(() =>
        {
            var raid = GameObjectCreator.CreateInitializedObject<MapEvent>();
            raid.SetBattleType(MapEvent.BattleTypes.Raid);
            raid.SetMapEventSettlement(Get<Settlement>(Server, selectedVillage ? villageId : townId));
            CampaignEventDispatcher.Instance.OnMapEventStarted(raid, Get<MobileParty>(Server, playerB.MobilePartyId).Party, raid.MapEventSettlement.Party);
        });

        if (selectedVillage)
            Assert.Equal(IssueOutcome.QuestCancel, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        else
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    public void CompanionSolutionUsesTheFrameworkAndAppliesTheOwnersOutcome(bool success, int casualties)
    {
        var (companionId, troopId) = SendCompanion();
        IssueBase clientIssue = null!;
        Owner.Call(() => clientIssue = IssueOf(Owner));
        Server.Call(() =>
        {
            var issue = IssueOf(Server);
            Assert.True(issue.IsSolvingWithAlternative);
            issue._failureChance = success ? -1 : 1;
            issue._alternativeSolutionCasualtyCount = casualties;
            issue.CompleteIssueWithAlternativeSolution();
            var roster = Get<MobileParty>(Server, playerA.MobilePartyId).MemberRoster;
            Assert.Equal(40 - casualties, roster.GetTroopCount(Get<CharacterObject>(Server, troopId)));
            Assert.Contains(roster.GetTroopRoster(), troop => troop.Character == Get<Hero>(Server, companionId).CharacterObject);
            Assert.DoesNotContain(Get<MobileParty>(Server, playerB.MobilePartyId).MemberRoster.GetTroopRoster(),
                troop => troop.Character == Get<Hero>(Server, companionId).CharacterObject);
        });

        AssertOutcome(success, success ? 0 : -5, success ? 50 : -30);
        Assert.Equal(IssueOutcome.AlternativeSolution, Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>()).Outcome);
        Owner.Call(() =>
        {
            var history = Campaign.Current.LogEntryHistory.GetGameActionLogs((JournalLogEntry entry) => entry.IsRelatedTo(clientIssue));
            var journal = Assert.Single(history);
            Assert.True(journal.GetEntries().Count() > 1);
            Assert.True(journal.IsEnded());
            Assert.Equal(!success, journal.IsEndedUnsuccessfully());
        });
    }

    [Fact]
    public void TheOwnersDailyTickKeepsTheOnlyReturningLog()
    {
        SendCompanion();
        var entries = 0;
        Owner.Call(() => entries = IssueOf(Owner).JournalEntries.Count);

        // Both the owner's and the server's daily tick reach the day the troops start returning
        Owner.Call(() => IssueOf(Owner).OnAlternativeSolutionSolvedAndTroopsAreReturning());
        Server.Call(() => IssueOf(Server).OnAlternativeSolutionSolvedAndTroopsAreReturning());

        Owner.Call(() => Assert.Equal(entries + 1, IssueOf(Owner).JournalEntries.Count));
    }

    private static (PlayerEncounter Encounter, MapEvent Battle) JoinVillageBattle()
    {
        var encounter = PlayerEncounter.Current;
        var battle = MobileParty.MainParty.MapEvent;
        Assert.NotNull(battle);
        encounter._mapEvent = battle;
        encounter.PlayerSide = BattleSideEnum.Defender;
        encounter._alternativeReceivedLootShips = new();
        return (encounter, battle);
    }

    private void WinVillageBattle()
    {
        Server.Call(() =>
        {
            // No survivors or loot to open a party or inventory screen in the headless campaign.
            var poachers = Get<MobileParty>(Server, poachersId);
            var battle = poachers.MapEvent;
            poachers.MemberRoster.Clear();
            poachers.ItemRoster.Clear();
            battle.BattleState = BattleState.DefenderVictory;
            battle.FinalizeEvent();
        }, new[] { AccessTools.Method(typeof(MapEvent), nameof(MapEvent.MovePartyToSuitablePositionOnMapEventFinalize)) });
    }

    private (string CompanionId, string TroopId) SendCompanion()
    {
        var companionId = environment.CreateRegisteredObject<Hero>();
        var troopId = environment.CreateRegisteredObject<CharacterObject>();
        foreach (var instance in Instances)
        {
            instance.Call(() =>
            {
                using (new AllowedThread())
                {
                    var companion = Get<Hero>(instance, companionId);
                    companion.Clan = Get<Hero>(instance, playerA.HeroId).Clan;
                    companion.SetSkillValue(DefaultSkills.Bow, 150);
                    var troop = Get<CharacterObject>(instance, troopId);
                    troop.Level = 15;
                    troop.UpgradeTargets = Array.Empty<CharacterObject>();
                    Assert.True(troop.Tier >= 2);
                }
            });
        }

        Owner.Call(() =>
        {
            Game.Current.PlayerTroop = Get<Hero>(Owner, playerA.HeroId).CharacterObject;
            var sent = IssueOf(Owner).AlternativeSolutionSentTroops;
            using (new AllowedThread())
            {
                sent.AddToCounts(Get<Hero>(Owner, companionId).CharacterObject, 1);
                sent.AddToCounts(Get<CharacterObject>(Owner, troopId), 40);
            }
            Assert.True(IssueOf(Owner).DoTroopsSatisfyAlternativeSolution(sent, out var explanation), explanation?.ToString());
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetHandle(Get<CharacterObject>(Server, troopId), out var handle));
                var delta = new TroopRosterData(new[] { new TroopRosterElementData(handle, 40, 0, 0) });
                Server.Resolve<IMessageBroker>().Publish(this, new PartyDoneLogicApplied(Owner.NetPeer,
                    PartyScreenHelper.PartyScreenMode.QuestTroopManage, delta,
                    playerA.HeroId, scenario.NotableId, QuestScenario.IssueId));
            });
            IssueOf(Owner).StartIssueWithAlternativeSolution();
        });

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkAlternativeSolutionAccepted>());
        return (companionId, troopId);
    }

    private static readonly List<(Hero Prisoner, BasicCharacterObject? PlayerTroop)> releases = new();

    // Records who the server took for its main hero, then frees the prisoner the way the captivity handler does
    private static bool RecordRelease(Hero prisoner)
    {
        releases.Add((prisoner, Game.Current?.PlayerTroop));
        using (new AllowedThread())
        {
            prisoner.PartyBelongedToAsPrisoner = null;
            prisoner.ChangeState(Hero.CharacterStates.Active);
        }
        return false;
    }

    private static void WithRecordedReleases(Action test)
    {
        var harmony = new Harmony($"poachers-release-{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(EndCaptivityAction), nameof(EndCaptivityAction.ApplyInternal)),
            prefix: new HarmonyMethod(typeof(ArmyOfPoachersTests), nameof(RecordRelease)) { priority = Priority.First });
        releases.Clear();
        try
        {
            test();
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            releases.Clear();
        }
    }

    private static void MakePrisoner(Hero hero, PartyBase captor)
    {
        using (new AllowedThread())
        {
            hero.ChangeState(Hero.CharacterStates.Prisoner);
            hero.PartyBelongedToAsPrisoner = captor;
        }
    }

    private IssueBase CreateIssue(EnvironmentInstance instance, Hero giver)
    {
        var town = Get<Town>(instance, townComponentId);
        var village = Get<Village>(instance, villageComponentId);
        var townSettlement = Get<Settlement>(instance, townId);
        var villageSettlement = Get<Settlement>(instance, villageId);
        townSettlement.SetSettlementComponent(town);
        villageSettlement.SetSettlementComponent(village);
        village.Bound = townSettlement;
        town.Security = 50;
        town.Prosperity = 1000;
        giver.StayingInSettlement = townSettlement;
        giver.Occupation = Occupation.Merchant;
        Campaign.Current.EncyclopediaManager ??= new EncyclopediaManager();
        Campaign.Current.EncyclopediaManager.CreateEncyclopediaPages();
        var journals = new JournalLogsCampaignBehavior();
        Campaign.Current.AddCampaignBehaviorManager(new CampaignBehaviorManager(new[] { journals }));
        journals.RegisterEvents();
        return new Issue(giver, village);
    }

    private void Accept()
    {
        Owner.Call(() =>
        {
            Game.Current.PlayerTroop = Get<Hero>(Owner, playerA.HeroId).CharacterObject;
            var giver = Get<Hero>(Owner, scenario.NotableId);
            var agent = new Mock<IAgent>();
            agent.SetupGet(candidate => candidate.Character).Returns(giver.CharacterObject);
            Campaign.Current.ConversationManager._conversationAgents.Clear();
            Campaign.Current.ConversationManager._conversationAgents.Add(agent.Object);
            Assert.Same(giver, Hero.OneToOneConversationHero);
            giver.Issue.StartIssueWithQuest();
            Assert.False(Owner.Resolve<IIssueOwnershipRegistry>().TryGetOwner(scenario.NotableId, QuestScenario.IssueId, out _));
            var quest = (Quest)giver.Issue.IssueQuest;
            Assert.True(quest.DialogCondition());
            quest.QuestAcceptedConsequences();
        });
        Assert.Equal(QuestScenario.ControllerA, scenario.OwnerOnServer());
    }

    private void AttachParty()
    {
        Server.Call(() => QuestOf(Server)._poachersParty = Get<MobileParty>(Server, poachersId));
        Server.Call(() => Server.Resolve<INetwork>().SendAll(new NetworkPoachersPartyCreated(scenario.NotableId,
            QuestScenario.IssueId, QuestScenario.ControllerA, poachersId)));
    }

    private void AssertOutcome(bool rewarded, float securityChange, float prosperityChange)
    {
        Server.Call(() =>
        {
            Assert.Equal(rewarded ? 1800 : 1000, Get<Hero>(Server, playerA.HeroId).Gold);
            Assert.Equal(1000, Get<Hero>(Server, playerB.HeroId).Gold);
            var town = Get<Settlement>(Server, townId).Town;
            Assert.Equal(50 + securityChange, town.Security);
            Assert.Equal(1000 + prosperityChange, town.Prosperity);
        });
        Owner.Call(() => Assert.DoesNotContain(Campaign.Current.QuestManager.Quests, quest => quest is Quest));
        Other.Call(() => Assert.DoesNotContain(Campaign.Current.QuestManager.Quests, quest => quest is Quest));
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkIssueFinalized>());
    }

    private IssueBase IssueOf(EnvironmentInstance instance) => Get<Hero>(instance, scenario.NotableId).Issue;
    private Quest QuestOf(EnvironmentInstance instance) => (Quest)scenario.QuestOf(instance);

    private static IQuestTypeDescriptor Descriptor(EnvironmentInstance instance)
    {
        Assert.True(instance.Resolve<IQuestTypeRegistry>().TryGetByName(typeof(Issue).Name, out var descriptor));
        return descriptor;
    }

    private static T Get<T>(EnvironmentInstance instance, string id) where T : class
    {
        Assert.True(instance.ObjectManager.TryGetObject<T>(id, out var value));
        return value;
    }
}
