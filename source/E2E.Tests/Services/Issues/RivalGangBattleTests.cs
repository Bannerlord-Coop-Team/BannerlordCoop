using Common.Network;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Players;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise gang battle replication and teardown while the owner is still connected.</summary>
public class RivalGangBattleTests : MapEventTestBase
{
    public RivalGangBattleTests(ITestOutputHelper output) : base(output) { }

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
