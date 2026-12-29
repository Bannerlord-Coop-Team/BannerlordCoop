using Common.Network;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.GameState.Messages;
using GameInterface.Services.Issues.Framework.Interface;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Players;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Issues;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Issue = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssue;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise gang battle replication and teardown while the owner is still connected.</summary>
public class RivalGangBattleTests : MapEventTestBase
{
    public RivalGangBattleTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void BattleEndCountsOnlyLossesReportedDuringTheFight()
    {
        var battle = CreateServerMapEvent();
        var allyId = JoinNewServerPartyToSide(battle.MapEventId, BattleSideEnum.Attacker);
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        RegisterAsPlayerParty("1", heroId, battle.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "1");

        Server.Call(() =>
        {
            EnsureEncounterModel();
            var party = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var hero = Server.GetRegisteredObject<Hero>(heroId);
            hero._partyBelongedTo = party;
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            quest._rivalGangLeaderParty = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            quest._allyGangLeaderParty = Server.GetRegisteredObject<MobileParty>(allyId);
            var service = Assert.IsType<RivalGangBattleService>(Server.Resolve<IRivalGangBattleService>());
            service.TrackFight(quest, hero, party, mapEvent);

            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            party.MemberRoster.AddToCounts(troop, 5, woundedCount: 1);
            var owner = mapEvent.AttackerSide.Parties.Single(p => p.Party == party.Party);
            owner.Update();
            Assert.True(Server.ObjectManager.TryGetId(owner, out var id));
            var fighters = owner.Troops.Where(t => t.Troop == troop && !t.IsWounded).ToArray();
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new NetworkTroopKilled(id, fighters[0].Descriptor.UniqueSeed));
            broker.Publish(this, new NetworkTroopKilled(id, fighters[1].Descriptor.UniqueSeed));
            broker.Publish(this, new NetworkTroopWounded(id, fighters[2].Descriptor.UniqueSeed));

            var totals = new List<(int, int)>();
            CampaignEvents.MapEventEnded.AddNonSerializedListener(this,
                ended => totals.Add((ended.AttackerSide.TroopCasualties, ended.DefenderSide.TroopCasualties)));
            try
            {
                Assert.True(service.Finish(quest, BattleState.AttackerVictory, betrayed: false));
            }
            finally
            {
                CampaignEvents.MapEventEnded.ClearListeners(this);
            }
            Assert.Equal((3, 0), Assert.Single(totals));
        }, BattleResultDisabledMethods);
    }

    [Fact]
    public void AbortingBeforeTheAllyJoinsNeverStartsPostBattleScreens()
    {
        var (battle, quest) = CommitGangFight();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);

            Assert.True(party.IsActive);
            Assert.False(Server.Resolve<IPlayerManager>().IsOwnerOfPartyDisconnected(party));
            var screens = Server.Resolve<PostBattleScreens>();
            var scheduled = false;
            screens.Schedule = (_, _) => scheduled = true;

            Server.Resolve<IRivalGangBattleService>().Abort(quest);

            Assert.True(mapEvent.IsFinalized);
            Assert.False(scheduled);
            Assert.False(screens.IsInScreens(party));
            Assert.Null(quest._rivalGangLeaderParty);
            Assert.Null(quest._allyGangLeaderParty);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void AnotherPlayerCannotJoinAndTheFightCannotStartAsAFieldBattle()
    {
        var (battle, _) = CommitGangFight();
        var observer = Clients.Last();
        var (_, otherId) = CreatePlayerHeroParty("2");
        TestEnvironment.ConnectRegisteredPlayer(observer, "2");
        Server.NetworkSentMessages.Clear();

        observer.Call(() =>
        {
            var other = observer.GetRegisteredObject<MobileParty>(otherId);
            var mapEvent = observer.GetRegisteredObject<MapEvent>(battle.MapEventId);
            Assert.False(mapEvent.CanPartyJoinBattle(other.Party, BattleSideEnum.Attacker));

            // A join submitted from a stale menu still has to be refused by the server.
            Assert.True(observer.ObjectManager.TryGetId(other.Party, out var id));
            observer.Resolve<INetwork>().SendAll(new NetworkRequestJoinBattle(
                Guid.NewGuid().ToString(), battle.MapEventId, id, BattleSideEnum.Attacker));
        }, MapEventDisabledMethods);
        Assert.False(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkJoinBattleReply>()).Accepted);
        Server.Call(() => Assert.Null(Server.GetRegisteredObject<MobileParty>(otherId).MapEvent));

        // The owner is already a participant, so an ordinary participant check would allow both starts.
        var owner = Clients.First();
        foreach (var mode in new[] { BattleStartMode.Simulation, BattleStartMode.Mission })
        {
            var id = Guid.NewGuid().ToString();
            owner.Call(() => owner.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
                id, (int)mode, battle.MapEventId, battle.AttackerPartyId)), MapEventDisabledMethods);
            var replies = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>();
            Assert.False(Assert.Single(replies, reply => reply.RequestId == id).Accepted);
        }
    }

    [Fact]
    public void JoiningDuringTheFightRestoresPrivacyFromTheUnstartedQuest()
    {
        var rivalId = TestEnvironment.CreateRegisteredObject<Hero>();
        var scenario = new QuestScenario(TestEnvironment, (instance, giver) =>
            new Issue(giver, instance.GetRegisteredObject<Hero>(rivalId)));
        var observer = scenario.ClientB;
        var battle = CreateServerMapEvent(commit: false, attackerId: scenario.OwnerPartyId);
        var router = Server.Resolve<TestNetworkRouter>();
        router.Disconnect(observer.NetPeer);

        var quest = (Quest)scenario.AttachQuest(Server, _ => (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest)));
        Server.Call(() =>
        {
            var owner = Server.GetRegisteredObject<Hero>(scenario.OwnerHeroId);
            var party = owner.PartyBelongedTo;
            quest._rivalGangLeaderParty = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var service = Assert.IsType<RivalGangBattleService>(Server.Resolve<IRivalGangBattleService>());
            service.TrackFight(quest, owner, party, party.MapEvent);
            Assert.True(Server.Resolve<IIssueOwnershipRegistry>().TrySetOwner(
                scenario.NotableId, QuestScenario.IssueId, QuestScenario.ControllerA));
            Campaign.Current.MapEventManager.OnMapEventCreated(party.MapEvent);
        }, MapEventDisabledMethods);

        // Restore the saved issue and party links. The observer missed the commit that carried the mark.
        var loaded = scenario.AttachQuest(observer, giver =>
        {
            giver.Issue._issueState = IssueBase.IssueState.SolvingWithQuestSolution;
            var rival = observer.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            rival.Party._mapEventSide = observer.GetRegisteredObject<MapEvent>(battle.MapEventId).DefenderSide;
            var copy = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            copy._rivalGangLeaderParty = rival;
            return copy;
        });
        router.Reconnect(observer.NetPeer);
        observer.Call(() =>
        {
            Assert.DoesNotContain(loaded, Campaign.Current.QuestManager.Quests);
            var mapEvent = observer.GetRegisteredObject<MapEvent>(battle.MapEventId);
            Assert.False(mapEvent.IsPrivateBattle());
            observer.Resolve<IMessageBroker>().Publish(this, new CampaignReady());
            Assert.True(mapEvent.IsPrivateBattle());
        });
        Server.SimulateMessage(this, new PlayerCampaignEntered(observer.NetPeer));
        observer.Call(() =>
        {
            var mapEvent = observer.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var other = observer.GetRegisteredObject<MobileParty>(scenario.OtherPartyId);
            Assert.False(mapEvent.CanPartyJoinBattle(other.Party, BattleSideEnum.Attacker));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void DestroyBeforeTheMissionNoticeDetachesTheBattleButKeepsTheTownEncounter()
    {
        var (battle, _) = CommitGangFight();
        var owner = Clients.First();
        var townId = TestEnvironment.CreateRegisteredObject<Settlement>();
        var encounter = SetMockPlayerEncounter(owner);
        owner.Call(() =>
        {
            var party = owner.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var mapEvent = owner.GetRegisteredObject<MapEvent>(battle.MapEventId);
            Campaign.Current.MainParty = party;
            Game.Current.PlayerTroop = party.LeaderHero.CharacterObject;
            var town = owner.GetRegisteredObject<Settlement>(townId);
            party._currentSettlement = town;
            encounter.EncounterSettlementAux = town;
            Assert.Same(mapEvent, party.MapEvent);

            owner.Resolve<MapEventRegistry>().OnClientDestroyed(mapEvent, battle.MapEventId);

            Assert.Null(party.MapEvent);
            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.Same(town, party.CurrentSettlement);
            Assert.Same(town, PlayerEncounter.EncounterSettlement);
        }, MapEventDisabledMethods);
    }

    private (MapEventContext Battle, Quest Quest) CommitGangFight()
    {
        var battle = CreateServerMapEvent(commit: false);
        var allyId = CreateServerParty();
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("1", heroId, battle.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "1");
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            quest._allyGangLeaderParty = Server.GetRegisteredObject<MobileParty>(allyId);
            quest._rivalGangLeaderParty = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            var service = Assert.IsType<RivalGangBattleService>(Server.Resolve<IRivalGangBattleService>());
            service.TrackFight(quest, Server.GetRegisteredObject<Hero>(heroId), party, party.MapEvent);
            Campaign.Current.MapEventManager.OnMapEventCreated(party.MapEvent);
        }, MapEventDisabledMethods);
        return (battle, quest);
    }
}
