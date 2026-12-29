using E2E.Tests.Services.MapEvents;
using GameInterface.Services.Issues.Quests.RivalGangMovingIn;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;
using Quest = SandBox.Issues.RivalGangMovingInIssueBehavior.RivalGangMovingInIssueQuest;

namespace E2E.Tests.Services.Issues;

/// <summary>Exercise the server's real battle finalization while the owner is still connected.</summary>
public class RivalGangBattleTests : MapEventTestBase
{
    public RivalGangBattleTests(ITestOutputHelper output) : base(output) { }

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
