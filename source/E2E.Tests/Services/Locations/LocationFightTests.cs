using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Players;
using Missions.Messages;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Exercise fight admission, catch-up and release on the same network as location elections.</summary>
public class LocationFightTests : LocationHostTestEnvironment
{
    public LocationFightTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    [Fact]
    public void NonHostStarts_RacingHostDenied_JoinGetsLatestState_DepartureReleasesFight()
    {
        string[] ids = { "A", "B", "C" };
        var (instance, _) = SetupSettlementLocation(ids);
        var clients = Clients.ToArray();
        var received = new List<NetworkLocationFight>[clients.Length];
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            var inbox = received[i] = new List<NetworkLocationFight>();
            string controllerId = ids[i];
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
            client.Call(() => client.Resolve<IMessageBroker>().Subscribe<NetworkLocationFight>(p => inbox.Add(p.What)));
        }

        MakeLocationMissionReady(clients[0], instance);
        MakeLocationMissionReady(clients[1], instance);
        var thug = Guid.NewGuid();
        var ally = new LocationFighter(Guid.NewGuid(), true, 100, 100);
        var fightId = Guid.NewGuid();
        void Send(int client, Guid id, LocationFightState state, float health)
        {
            var fighters = new[] { ally, new LocationFighter(thug, false, health, 100) };
            clients[client].Call(() => clients[client].Resolve<INetwork>().SendAll(
                new NetworkLocationFight(instance, id, ids[client], fighters, state)));
        }

        Send(1, fightId, LocationFightState.Start, 100);
        Assert.Equal(fightId, Assert.Single(received[0]).FightId);
        Send(0, Guid.NewGuid(), LocationFightState.Start, 100);
        Assert.Equal(LocationFightState.Denied, received[0].Last().State);
        Assert.Equal(fightId, Assert.Single(received[1]).FightId);

        Send(1, fightId, LocationFightState.Progress, 35);
        Assert.Empty(received[2]);
        MakeLocationMissionReady(clients[2], instance);
        var snapshot = Assert.Single(received[2]);
        Assert.Equal(fightId, snapshot.FightId);
        Assert.Equal(35f, Assert.Single(snapshot.Fighters, f => f.AgentId == thug).Health);

        DepartBattle("B", instance);
        Assert.Equal(LocationFightState.Cancelled, received[2].Last().State);
        var next = Guid.NewGuid();
        Send(0, next, LocationFightState.Start, 35);
        Send(0, next, LocationFightState.Won, 0);
        Assert.Equal(next, received[2].Last().FightId);
        Assert.Equal(LocationFightState.Won, received[2].Last().State);
    }
}
