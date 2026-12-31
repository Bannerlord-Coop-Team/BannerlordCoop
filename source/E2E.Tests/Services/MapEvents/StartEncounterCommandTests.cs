#if DEBUG
using Common.Commands;
using Coop.Api.Commands;
using GameInterface.Services.Players;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class StartEncounterCommandTests : MapEventTestBase
{
    public StartEncounterCommandTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void AttachedPlayerFollowerJoinsTheLeadersSideOnEveryPeer()
    {
        string armyId = TestEnvironment.CreateRegisteredObject<Army>();
        string followerId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string enemyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        RegisterAsPlayerParty("follower", TestEnvironment.CreateRegisteredObject<Hero>(), followerId);
        var owner = Clients.First();
        owner.Call(() => Campaign.Current.MainParty = owner.GetRegisteredObject<MobileParty>(followerId));

        CoopCommandResult? result = null;
        string? leaderId = null;
        string? mapEventId = null;
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer("follower", owner.NetPeer);
            var army = Server.GetRegisteredObject<Army>(armyId);
            var leader = army.LeaderParty;
            var follower = Server.GetRegisteredObject<MobileParty>(followerId);
            var enemy = Server.GetRegisteredObject<MobileParty>(enemyId);
            follower.Army = army;
            army.AddPartyToMergedParties(follower);
            FactionManager.DeclareWar(enemy.MapFaction, leader.MapFaction);
            Assert.True(Server.ObjectManager.TryGetId(leader, out leaderId));

            result = Server.Resolve<ICoopCommandRegistry>().ProcessCommand("coop.debug.map_event.start_encounter",
                new CoopCommandArgsFactory().FromValues(new[] { enemyId, leaderId! }));
            Assert.True(result!.Succeeded, result.Output);
            Assert.True(Server.ObjectManager.TryGetId(leader.MapEvent, out mapEventId));
        }, MapEventDisabledMethods);

        foreach (var instance in Clients.Append(Server))
        {
            instance.Call(() =>
            {
                var mapEvent = instance.GetRegisteredObject<MapEvent>(mapEventId!);
                Assert.Equal(new[] { enemyId }, PartyIds(instance, mapEvent.AttackerSide));
                Assert.Equal(new[] { leaderId, followerId }, PartyIds(instance, mapEvent.DefenderSide));
                Assert.Same(mapEvent, instance.GetRegisteredObject<MobileParty>(followerId).MapEvent);
            });
        }
    }

    private static string[] PartyIds(E2E.Tests.Environment.Instance.EnvironmentInstance instance, MapEventSide side) =>
        side.Parties.Select(party =>
        {
            Assert.True(instance.ObjectManager.TryGetId(party.Party.MobileParty, out var id));
            return id;
        }).ToArray();
}
#endif
