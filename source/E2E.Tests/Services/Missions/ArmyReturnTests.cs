using Common.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.Mock;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks who simulates an AI lord's troops while the leader that supplied them is away and after it returns.</summary>
public class ArmyReturnTests : MissionTestEnvironment
{
    private const int A = 0;
    private const int Enemy = 1;
    private const int B = 2;
    private const int C = 3;
    private const int LordTroops = 2;

    private static readonly string[] Ids = { "A", "enemy", "B", "C" };
    private readonly EnvironmentInstance[] clients;
    private readonly MockMission[] missions = new MockMission[4];
    private readonly CoopBattleController[] battles = new CoopBattleController[4];
    private readonly CoopTroopSupplier[] suppliers = new CoopTroopSupplier[4];
    private string battleId = null!;
    private string troopId = null!;
    private string lordParty = null!;
    private string[] parties = null!;
    private BattleArmy army = null!;
    private BattleHostAssignment roles = null!;

    public ArmyReturnTests(ITestOutputHelper output) : base(output, numClients: 4) => clients = Clients.ToArray();

    [Theory]
    [InlineData("B", false)]
    [InlineData("B", true)]
    [InlineData("enemy", false)]
    [InlineData("enemy", true)]
    public void LeadersLordPartyPassesToTheHostAndBackWhenTheLeaderReturnsBeforeReady(string host, bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, host);
        var lordTroops = LordAgents(A);
        Assert.Equal(LordTroops, lordTroops.Length);
        foreach (int i in new[] { B, C })
            AssertHolder(i, lordTroops, "A");

        LeaderDeparts(connectionLost);
        foreach (int i in new[] { B, C })
            AssertHolder(i, lordTroops, host);

        LeaderReturns(fixture, connectionLost);
        foreach (int i in new[] { A, B, C })
            Assert.Equal(lordTroops, LordAgents(i));
        Assert.Equal(FieldedAgents(B), FieldedAgents(A));

        clients[A].Call(() =>
        {
            battles[A].ArmyDeployment.Flush(0);
            battles[A].ArmyDeployment.RequestReady();
        });
        for (int pass = 0; pass < 2; pass++)
            foreach (var client in clients) client.PumpGameThread();
        foreach (int i in new[] { A, B, C })
        {
            Assert.True(battles[i].ArmyDeployment.IsActive);
            AssertHolder(i, lordTroops, "A");
        }
    }

    [Theory]
    [InlineData("enemy", false)]
    [InlineData("enemy", true)]
    [InlineData("C", false)]
    public void ReturningLeaderGetsItsLordTroopsWhileAnotherMemberIsStillLoading(string host, bool connectionLost)
    {
        using var fixture = new MissionEngineFixture();
        EnterBattle(fixture, host);
        Field(A, supplied: 0, lordSupplied: 0);
        Field(C, supplied: 0);
        var lordTroops = LordAgents(C);
        Assert.Equal(LordTroops, lordTroops.Length);

        LeaderDeparts(connectionLost);
        EnterAgain(fixture, connectionLost);
        Field(B, supplied: 0);
        Tick(A);

        Assert.Equal(lordTroops, LordAgents(A));
        Assert.Equal(FieldedAgents(C), FieldedAgents(A));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void PeersAgreeOnLordTroopsWhenTheLeaderLeavesWhileTheFreezeIsInFlight(bool connectionLost, bool otherCaptain)
    {
        using var fixture = new MissionEngineFixture();
        OpenDeployment(fixture, "B");
        var lordTroops = LordAgents(A);
        if (otherCaptain)
            clients[C].Call(() => clients[C].Resolve<MockBattleNetwork>().Send("B", new NetworkArmyClaimRequest(battleId, "A", 1,
                new ArmyClaim("C", Guid.NewGuid(), slot: 0, generation: 0, captain: true))));
        var host = clients[B].Resolve<MockBattleNetwork>();
        host.RouteMessages = false;
        clients[A].Call(battles[A].ArmyDeployment.RequestReady);
        var frozen = host.NetworkSentMessages.GetMessages<NetworkArmyPlan>().Last(plan => plan.Phase == ArmyPlanPhase.Frozen);
        host.RouteMessages = true;

        // B froze before the leader left. C hears about the departure first.
        LeaderDeparts(connectionLost);
        clients[B].Call(() => host.Send("C", frozen));
        for (int pass = 0; pass < 2; pass++)
            foreach (int i in new[] { C, B, Enemy }) clients[i].PumpGameThread();

        foreach (int i in new[] { B, C })
        {
            Assert.True(battles[i].ArmyDeployment.IsActive);
            AssertHolder(i, lordTroops, otherCaptain ? "C" : "B");
        }
        Assert.Equal(Revisions(B, lordTroops), Revisions(C, lordTroops));
    }

    private void EnterBattle(MissionEngineFixture fixture, string host)
    {
        (battleId, var partyIds) = SetupCoopBattle("A", "enemy", "B", "C", "lord");
        var keys = AttackerPartyIds(partyIds[A], partyIds[B], partyIds[C], partyIds[4]);
        parties = new[] { keys[0], "", keys[1], keys[2] };
        lordParty = keys[3];
        troopId = CreateRegisteredObject<CharacterObject>();
        army = new BattleArmy("A", new[] { "A", "B", "C" }, keys);
        roles = new BattleHostAssignment(host, Ids.Where(id => id != host).ToArray(), 1);
        for (int i = 0; i < clients.Length; i++) Enter(fixture, i);
    }

    private void OpenDeployment(MissionEngineFixture fixture, string host)
    {
        EnterBattle(fixture, host);
        Field(A, supplied: 0, lordSupplied: 0);
        Field(B, supplied: 0);
        Field(C, supplied: 0);
        foreach (int i in new[] { A, B, C })
        {
            clients[i].Call(battles[i].ArmyDeployment.OpenLayout);
            Tick(i);
        }
        Assert.NotNull(battles[B].ArmyDeployment.LocalPlan.Layout);
    }

    private void Enter(MissionEngineFixture fixture, int i) => clients[i].Call(() =>
    {
        (missions[i], battles[i]) = EnterArmyBattle(fixture, clients[i], battleId, new[] { army }, roles,
            i == Enemy ? BattleSideEnum.Defender : BattleSideEnum.Attacker);
        BattleSpawnGate.BeginBattle(battleId);
        foreach (var id in Ids.Where(id => id != Ids[i]))
            clients[i].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered(id, battleId));
    });

    // Fields whatever the grant says this client has not supplied yet.
    private void Field(int i, int supplied, int? lordSupplied = null) => clients[i].Call(() =>
    {
        var troop = new TroopReserveEntry(15, troopId, 0);
        var grants = new List<PartyReserve> { new(parties[i], supplied, new[] { troop }, isReceiverPlayerParty: true) };
        if (lordSupplied.HasValue)
            grants.Add(new PartyReserve(lordParty, lordSupplied.Value, new[] { troop, new TroopReserveEntry(16, troopId, 0) }));
        suppliers[i] = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, clients[i].ObjectManager, new BattleAgentBudget());
        suppliers[i].SetReserve(grants.ToArray(), sideTotal: 5, playerOwnedParties: 3, authoritativeBattleSize: 1000);
        FieldArmyWave(clients[i], missions[i], suppliers[i], suppliers[i].NumTroopsNotSupplied);
        Tick(i);
    });

    private void Tick(int i) => clients[i].Call(() =>
        WithArmySupplier(battleId, suppliers[i], () => battles[i].OnMissionTick(0f)));

    private void LeaderDeparts(bool connectionLost)
    {
        foreach (int i in new[] { C, B, Enemy })
        {
            clients[i].Call(() =>
            {
                var broker = clients[i].Resolve<IMessageBroker>();
                if (connectionLost) broker.Publish(this, new MissionPeerDisconnected("A", battleId));
                else broker.Publish(this, new MissionPeerLeft("A", battleId));
            });
            clients[i].PumpGameThread();
        }
        // Ending a mission clears the battle gate that every headless client shares. Enter sets it again.
        clients[A].Call(battles[A].OnEndMissionInternal);
    }

    private void LeaderReturns(MissionEngineFixture fixture, bool connectionLost)
    {
        EnterAgain(fixture, connectionLost);
        clients[A].Call(battles[A].ArmyDeployment.OpenLayout);
        Tick(A);
        Assert.True(battles[A].ArmyDeployment.IsRosterReady);
        Assert.True(battles[A].ArmyDeployment.CanReady);
    }

    private void EnterAgain(MissionEngineFixture fixture, bool connectionLost)
    {
        Enter(fixture, A);
        // The enemy and a member that is still loading have fielded nothing, so any supplier satisfies their handlers.
        foreach (int i in new[] { B, C, Enemy })
            clients[i].Call(() => WithArmySupplier(battleId, suppliers[i] ?? suppliers[C], () =>
                clients[i].Resolve<IMessageBroker>().Publish(this, new NetworkMissionPeerEntered("A", battleId))));
        // A withdrawal forgets the leader's own party, while the lord's supply pointer stays where it was.
        Field(A, supplied: connectionLost ? 1 : 0, lordSupplied: LordTroops);
    }

    private Guid[] LordAgents(int i) => Agents(i, info => ((CoopAgentOrigin)info.Agent.Origin).MapEventPartyId == lordParty);

    private Guid[] FieldedAgents(int i) => Agents(i, _ => true);

    private Guid[] Agents(int i, Func<CoopAgentInfo, bool> filter)
    {
        var registry = clients[i].Resolve<INetworkAgentRegistry>();
        return registry.GetControllerIds().SelectMany(registry.GetAgents).Where(filter)
            .Select(info => info.AgentId).OrderBy(id => id).ToArray();
    }

    private long[] Revisions(int i, Guid[] agents)
    {
        var registry = clients[i].Resolve<INetworkAgentRegistry>();
        return agents.Select(id => registry.TryGetAgentInfo(id, out var info) ? info.AuthorityRevision : -1).ToArray();
    }

    private void AssertHolder(int i, Guid[] agents, string holder)
    {
        var registry = clients[i].Resolve<INetworkAgentRegistry>();
        foreach (var id in agents)
        {
            Assert.True(registry.TryGetAgentInfo(id, out var info), $"{Ids[i]} lost {id}");
            Assert.Equal((Ids[i], holder), (Ids[i], info.CurrentAuthority));
        }
    }
}
