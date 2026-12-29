using Coop.Api.Messaging;
using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.MapEventParties.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit.Abstractions;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise the server's real battle finalization while the owner is still connected.</summary>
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
            service.TrackFight(quest, hero, party);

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
        var battle = CreateServerMapEvent();
        var allyId = CreateServerParty();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("1", heroId, battle.AttackerPartyId);
        TestEnvironment.ConnectRegisteredPlayer(Clients.First(), "1");

        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId);
            var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
            var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            quest._rivalGangLeaderParty = Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId);
            quest._allyGangLeaderParty = Server.GetRegisteredObject<MobileParty>(allyId);
            var battles = Server.Resolve<IRivalGangBattleService>();
            var service = Assert.IsType<RivalGangBattleService>(battles);
            service.TrackFight(quest, Server.GetRegisteredObject<Hero>(heroId), party);

            Assert.True(party.IsActive);
            Assert.False(Server.Resolve<IPlayerManager>().IsOwnerOfPartyDisconnected(party));
            var screens = Server.Resolve<PostBattleScreens>();
            var scheduled = false;
            screens.Schedule = (_, _) => scheduled = true;

            service.Abort(quest);

            Assert.True(mapEvent.IsFinalized);
            Assert.False(scheduled);
            Assert.False(screens.IsInScreens(party));
            Assert.Null(quest._rivalGangLeaderParty);
            Assert.Null(quest._allyGangLeaderParty);
        }, MapEventDisabledMethods);
    }
}
