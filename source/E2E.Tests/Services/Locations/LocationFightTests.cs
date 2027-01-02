using Common.Network;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.Players;
using Missions.Locations;
using Missions.Messages;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Locations;

/// <summary>Exercise fight admission, catch-up and release on the same network as location elections.</summary>
public class LocationFightTests : LocationHostTestEnvironment
{
    // MessageBroker holds subscribers weakly, so a bare lambda can be collected mid-test.
    private readonly List<Delegate> handlers = new();

    public LocationFightTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    [Fact]
    public void NonHostStarts_RacingHostDenied_JoinGetsLatestState_DepartureReleasesFight()
    {
        string[] ids = { "A", "B", "C" };
        var (instance, _) = SetupSettlementLocation(ids);
        var clients = Clients.ToArray();
        var refused = new List<NetworkLocationFightRefused>();
        Record(clients[0], refused);
        var received = new List<NetworkLocationFight>[clients.Length];
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            var inbox = received[i] = new List<NetworkLocationFight>();
            string controllerId = ids[i];
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
            Record(client, inbox);
        }

        MakeLocationMissionReady(clients[0], instance);
        MakeLocationMissionReady(clients[1], instance);
        var thug = Guid.NewGuid();
        var ally = new LocationFighter(Guid.NewGuid(), true, 100, 100);
        var fightId = Guid.NewGuid();
        void Send(int client, Guid id, LocationFightState state, float health)
        {
            var fighters = new[] { ally, new LocationFighter(thug, false, health, 100, isNpc: true) };
            clients[client].Call(() =>
            {
                var network = clients[client].Resolve<INetwork>();
                if (state == LocationFightState.Start) network.SendAll(new NetworkRequestLocationFight(instance, id, fighters));
                else network.SendAll(new NetworkLocationFight(instance, id, ids[client], fighters, state));
            });
        }

        Send(1, fightId, LocationFightState.Start, 100);
        Assert.Equal(fightId, Assert.Single(received[0]).FightId);
        var competing = Guid.NewGuid();
        Send(0, competing, LocationFightState.Start, 100);
        Assert.Equal(competing, Assert.Single(refused).FightId);
        Assert.Equal(fightId, Assert.Single(received[1]).FightId);

        Send(1, fightId, LocationFightState.Progress, 35);
        Assert.Single(received[1]);
        Assert.Empty(received[2]);
        MakeLocationMissionReady(clients[2], instance);
        var snapshot = Assert.Single(received[2]);
        Assert.Equal(fightId, snapshot.FightId);
        Assert.Equal(LocationFightState.Progress, snapshot.State);
        Assert.Equal(35f, Assert.Single(snapshot.Fighters, f => f.AgentId == thug).Health);

        DepartBattle("B", instance);
        Assert.Equal(LocationFightState.Cancelled, received[2].Last().State);
        var next = Guid.NewGuid();
        Send(0, next, LocationFightState.Start, 35);
        Send(0, next, LocationFightState.Won, 0);
        Assert.Equal(LocationFightState.Start, received[0].Last().State);
        Assert.Equal(next, received[2].Last().FightId);
        Assert.Equal(LocationFightState.Won, received[2].Last().State);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void StarterLeavesBeforeNotableIsHit_RestoresHealthForHostAndLateJoiner(bool reportedBoost, bool culpritFell)
    {
        string[] ids = { "A", "B", "C" };
        var (instance, _) = SetupSettlementLocation(ids);
        var clients = Clients.ToArray();
        var host = new List<NetworkLocationFight>();
        var late = new List<NetworkLocationFightRoster>();
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            string id = ids[i];
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(id, client.NetPeer));
        }
        Record(clients[0], host);
        Record(clients[2], late);
        MakeLocationMissionReady(clients[0], instance);
        MakeLocationMissionReady(clients[1], instance);

        var notable = new LocationFighter(Guid.NewGuid(), false, 71, 110, isNpc: true);
        var culprit = new LocationFighter(Guid.NewGuid(), true, 80, 100, isNpc: true);
        var player = new LocationFighter(Guid.NewGuid(), true, 100, 100);
        var fightId = Guid.NewGuid();
        void Progress(LocationFighter target, LocationFighter ally) =>
            clients[1].Call(() => clients[1].Resolve<INetwork>().SendAll(
                new NetworkLocationFight(instance, fightId, "B", new[] { player, target, ally }, LocationFightState.Progress)));

        clients[1].Call(() => clients[1].Resolve<INetwork>().SendAll(
            new NetworkRequestLocationFight(instance, fightId, new[] { player, notable, culprit })));
        Assert.Equal(notable, Assert.Single(Assert.Single(host).Fighters, f => f.AgentId == notable.AgentId));
        var boosted = new LocationFighter(notable.AgentId, false, 350, 350, true);
        if (reportedBoost)
        {
            Progress(boosted, new LocationFighter(culprit.AgentId, true, 350, 350, true));
            Assert.Equal(boosted, Assert.Single(host.Last().Fighters, f => f.AgentId == notable.AgentId));
        }
        if (culpritFell)
            Progress(boosted,
                new LocationFighter(culprit.AgentId, true, 0, 350, true, LocationDespawnReason.Died));

        DepartBattle("B", instance);
        MakeLocationMissionReady(clients[2], instance);

        void AssertCancelled(LocationFighter[] fighters)
        {
            Assert.Equal(notable, Assert.Single(fighters, f => f.AgentId == notable.AgentId));
            var ally = Assert.Single(fighters, f => f.AgentId == culprit.AgentId);
            if (culpritFell) Assert.Equal(LocationDespawnReason.Died, ally.RemovalReason);
            else Assert.Equal(culprit, ally);
        }

        AssertCancelled(Assert.Single(host, m => m.State == LocationFightState.Cancelled).Fighters);
        var history = Assert.Single(late).Results ?? Array.Empty<LocationFighter>();
        if (reportedBoost) AssertCancelled(history);
        else Assert.Empty(history);
    }

    [Fact]
    public void LoadingSuccessor_GetsFinalHealth_AndRepopulatedAlleyKeepsItsCasualties()
    {
        var (instance, _) = SetupSettlementLocation("A", "B", "C");
        var clients = Clients.ToArray();
        var requests = new List<NetworkLocationFight>();
        var snapshots = new List<NetworkLocationFightRoster>();
        for (int i = 0; i < clients.Length; i++)
        {
            var client = clients[i];
            string id = new[] { "A", "B", "C" }[i];
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(id, client.NetPeer));
        }
        var refused = new List<NetworkLocationFightRefused>();
        Record(clients[0], refused);
        Record(clients[0], requests);
        Record(clients[1], snapshots);

        void Populate(int host, Guid first, Guid second)
        {
            var members = new[]
            {
                new LocationFightMember(first, LocationFightHistory.SlotKey("1", 0, false, "thug", null), "1"),
                new LocationFightMember(second, LocationFightHistory.SlotKey("1", 1, false, "thug", null), "1")
            };
            clients[host].Call(() => clients[host].Resolve<INetwork>().SendAll(new NetworkLocationFightRoster(instance, members)));
        }

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var player = new LocationFighter(Guid.NewGuid(), true, 100, 100);
        var fightId = Guid.NewGuid();
        void Send(LocationFightState state, params LocationFighter[] enemies)
        {
            var fighters = new[] { player }.Concat(enemies).ToArray();
            clients[0].Call(() =>
            {
                var network = clients[0].Resolve<INetwork>();
                if (state == LocationFightState.Start) network.SendAll(new NetworkRequestLocationFight(instance, fightId, fighters));
                else network.SendAll(new NetworkLocationFight(instance, fightId, "A", fighters, state));
            });
        }

        MakeLocationMissionReady(clients[0], instance);
        Populate(0, first, second);
        var thug = new LocationFighter(first, false, 100, 100, true);
        Send(LocationFightState.Start, thug);
        Assert.Equal(fightId, Assert.Single(refused).FightId);

        fightId = Guid.NewGuid();
        Send(LocationFightState.Start, thug, new LocationFighter(second, false, 100, 100, true));
        Assert.Equal(LocationFightState.Start, requests.Last().State);
        Send(LocationFightState.Lost, new LocationFighter(first, false, 0, 100, true, LocationDespawnReason.Unconscious),
            new LocationFighter(second, false, 34, 100, true));
        DepartBattle("A", instance);
        MakeLocationMissionReady(clients[1], instance);
        var previous = Assert.Single(snapshots);
        Assert.Equal(34f, Assert.Single(previous.Results, f => f.AgentId == second).Health);

        var freshFirst = Guid.NewGuid();
        var freshSecond = Guid.NewGuid();
        Populate(1, freshFirst, freshSecond);
        Assert.Equal(2, snapshots.Count);
        var updated = snapshots.Last();
        var casualty = Assert.Single(updated.Results, f => f.AgentId == freshFirst);
        Assert.Equal(0f, casualty.Health);
        Assert.Equal(LocationDespawnReason.Unconscious, casualty.RemovalReason);
        Assert.Equal(34f, Assert.Single(updated.Results, f => f.AgentId == freshSecond).Health);
        Assert.Equal(2, updated.Results.Length);

        snapshots.Clear();
        DepartBattle("B", instance, isInstanceEmpty: true);
        MakeLocationMissionReady(clients[1], instance);
        Populate(1, Guid.NewGuid(), Guid.NewGuid());
        var nextVisit = Assert.Single(snapshots);
        Assert.Equal(2, nextVisit.Members.Length);
        Assert.Empty(nextVisit.Results ?? Array.Empty<LocationFighter>());
    }

    [Fact]
    public void Cancel_RestoresTemporaryHealthButKeepsDamageAndCasualtiesForLateArrivals()
    {
        var history = new LocationFightHistory();
        var notable = new LocationFighter(Guid.NewGuid(), false, 61, 110, true);
        var guard = new LocationFighter(Guid.NewGuid(), false, 100, 100, true);
        var ally = new LocationFighter(Guid.NewGuid(), true, 70, 90, true);
        var request = new NetworkRequestLocationFight("village", Guid.NewGuid(), new[] { notable, guard, ally });
        var start = history.TryStart(request, "A", ready: true);
        var damaged = new LocationFighter(guard.AgentId, false, 42, 100, true);
        var down = new LocationFighter(ally.AgentId, true, 0, 350, true, LocationDespawnReason.Unconscious);
        var boosted = new LocationFighter(notable.AgentId, false, 275, 350, true);
        history.Apply(new NetworkLocationFight(start.InstanceId, start.FightId, start.StarterId,
            new[] { boosted, damaged, down }, LocationFightState.Progress));

        var cancelled = history.Apply(start.WithState(LocationFightState.Cancelled));
        Assert.Equal(new[] { notable, damaged, down }, cancelled.Fighters);
        var results = history.Snapshot(start.InstanceId).Results;
        Assert.Equal(notable, Assert.Single(results, f => f.AgentId == notable.AgentId));
        Assert.Equal(damaged, Assert.Single(results, f => f.AgentId == guard.AgentId));
        Assert.Equal(down, Assert.Single(results, f => f.AgentId == ally.AgentId));
    }

    private void Record<T>(EnvironmentInstance client, List<T> inbox) where T : IMessage
    {
        Action<MessagePayload<T>> handler = payload => inbox.Add(payload.What);
        handlers.Add(handler);
        client.Call(() => client.Resolve<IMessageBroker>().Subscribe(handler));
    }
}
