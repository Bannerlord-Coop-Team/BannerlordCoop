using E2E.Tests.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Configuration;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Tests.Utils;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Battle host election with the server's "preferredBattleHosts" mod-config list (BR-010, BR-013).</summary>
public class PreferredBattleHostTests : MissionTestEnvironment, IDisposable
{
    private readonly ModOptions previousOptions = ModConfigProvider.ModOptions;

    public PreferredBattleHostTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    public new void Dispose()
    {
        ModConfigProvider.ModOptions = previousOptions;
        base.Dispose();
    }

    [Fact]
    public void PreferredHostStillLoading_IsElectedOverTheFirstReadyPlayer()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-B");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        AssertNoHost(mapEventId);
        EnterBattle(clients[1], mapEventId);

        AssertHost(Server, mapEventId, "ctrl-B", "ctrl-A");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-B", "ctrl-A");
        Assert.All(Server.NetworkSentMessages.GetMessages<NetworkBattleHostAssigned>(), message => Assert.Equal(1, message.Epoch));
    }

    [Fact]
    public void PreferredHostThatNeverLoads_FallsBackToTheFirstReadyPlayerAfterTheWait()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.Resolve<BattleHostHandler>().PreferredHostWait = TimeSpan.Zero);

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        AssertNoHost(mapEventId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));

        AssertHost(Server, mapEventId, "ctrl-A", "ctrl-B");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-A", "ctrl-B");
    }

    [Fact]
    public void PreferredPlayers_GoAheadOfOthersInTheSuccessorLineByRank()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-A", "ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        EnterBattle(clients[2], mapEventId);

        AssertHost(Server, mapEventId, "ctrl-A", "ctrl-C", "ctrl-B");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-A", "ctrl-C", "ctrl-B");
    }

    [Fact]
    public void HeldPlayerDisconnects_ThenThePreferredHostLoadsAndHostsAlone()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        AssertNoHost(mapEventId);
        Disconnect(clients[0], "ctrl-A", mapEventId);
        EnterBattle(clients[2], mapEventId);

        AssertHost(Server, mapEventId, "ctrl-C");
    }

    [Fact]
    public void HeldPlayerDepartsDuringTheHold_IsNotElected()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.Resolve<BattleHostHandler>().PreferredHostWait = TimeSpan.Zero);

        EnterBattle(clients[0], mapEventId);
        DepartBattle("ctrl-A", mapEventId);
        Tick();

        AssertNoHost(mapEventId);
    }

    [Fact]
    public void HigherRankedPreferredHostLoadingLate_WinsOverALowerRankedReadyOne()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C", "ctrl-B");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[1], mapEventId);
        AssertNoHost(mapEventId);
        EnterBattle(clients[2], mapEventId);

        AssertHost(Server, mapEventId, "ctrl-C", "ctrl-B");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-C", "ctrl-B");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PreferredHostThatLeftWhileLoading_DoesNotHoldTheElection(bool wasRetreat, bool hideout)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        if (hideout)
            Server.Call(() => Server.GetRegisteredObject<MapEvent>(mapEventId).SetBattleType(MapEvent.BattleTypes.Hideout));

        EnterBattle(clients[2], mapEventId, missionReady: false);
        DepartBattle("ctrl-C", mapEventId, wasRetreat);
        // A graceful leaver keeps its party on the map event, and a hideout leaver is never marked withdrawn.
        Assert.NotNull(GetMapEventPartyId(mapEventId, partyIds[2]));
        EnterBattle(clients[0], mapEventId);

        AssertHost(Server, mapEventId, "ctrl-A");
    }

    [Fact]
    public void PreferredAssaultLeaderReenteringAHideoutAfterLeaving_ClearsItsDepartureAndIsWaitedForAgain()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        // The preferred host leads the assault, so the hold and the hideout leader wait both wait for it once re-entry clears its departure
        SetPreferredHosts("ctrl-A");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.GetRegisteredObject<MapEvent>(mapEventId).SetBattleType(MapEvent.BattleTypes.Hideout));

        EnterBattle(clients[0], mapEventId, missionReady: false);
        DepartBattle("ctrl-A", mapEventId, wasRetreat: true);
        EnterBattle(clients[0], mapEventId, missionReady: false);
        EnterBattle(clients[2], mapEventId);
        AssertNoHost(mapEventId);

        MakeMissionReady(clients[0], mapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal("ctrl-A", assignment.HostControllerId);
        });
    }

    [Fact]
    public void PreferredHostThatIsNotTheHideoutLeader_HoldsTheElectionThenTheLeaderHosts()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.GetRegisteredObject<MapEvent>(mapEventId).SetBattleType(MapEvent.BattleTypes.Hideout));

        // The assault leader would host at once, so only the hold for the loading preferred host keeps the election open
        EnterBattle(clients[2], mapEventId, missionReady: false);
        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        AssertNoHost(mapEventId);

        MakeMissionReady(clients[2], mapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal("ctrl-A", assignment.HostControllerId);
        });
    }

    [Fact]
    public void PreferredHostWaitingForTheHideoutLeader_DoesNotHoldTheLeader()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.GetRegisteredObject<MapEvent>(mapEventId).SetBattleType(MapEvent.BattleTypes.Hideout));

        // The ready preferred host waits for the assault leader, so the leader hosts as soon as it is ready
        EnterBattle(clients[2], mapEventId);
        AssertNoHost(mapEventId);
        EnterBattle(clients[0], mapEventId);

        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal("ctrl-A", assignment.HostControllerId);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AwaitedPreferredHostLeaving_EndsTheHoldAtOnce(bool disconnect)
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        try
        {
            GiveRoster(mapEventId, partyIds[2], 3);
            var leaverMepId = GetMapEventPartyId(mapEventId, partyIds[2]);

            EnterBattle(clients[2], mapEventId, missionReady: false);
            EnterBattle(clients[0], mapEventId);
            AssertNoHost(mapEventId);
            int baseline = clients[0].InternalMessages.GetMessages<NetworkBattleTroopReserve>().Count();

            if (disconnect)
                Disconnect(clients[2], "ctrl-C", mapEventId);
            else
                DepartBattle("ctrl-C", mapEventId);

            AssertHost(Server, mapEventId, "ctrl-A");
            // The host elected on release is granted the dropped leaver's party with the election.
            var grants = clients[0].InternalMessages.GetMessages<NetworkBattleTroopReserve>().Skip(baseline)
                .Where(message => message.MapEventId == mapEventId);
            Assert.Single(grants.Where(grant => grant.Parties.Any(party => party.PartyId == leaverMepId)));
        }
        finally
        {
            CoopTroopSupplierRegistry.ClearBattle(mapEventId);
        }
    }

    [Fact]
    public void InstanceEmptyingOut_DropsTheHeldElection()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        AssertNoHost(mapEventId);
        DepartBattle("ctrl-A", mapEventId, isInstanceEmpty: true);

        // A hold left behind would keep its old 5 s deadline, so B would join it and nobody would be elected.
        Server.Call(() => Server.Resolve<BattleHostHandler>().PreferredHostWait = TimeSpan.Zero);
        EnterBattle(clients[1], mapEventId);
        Tick();

        AssertHost(Server, mapEventId, "ctrl-B");
    }

    [Fact]
    public void PreferredHostLeavingMidBattle_MigratesToTheNextByRank()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-B", "ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[2], mapEventId);
        AssertNoHost(mapEventId);
        EnterBattle(clients[1], mapEventId);
        AssertHost(Server, mapEventId, "ctrl-B", "ctrl-C", "ctrl-A");

        DepartBattle("ctrl-B", mapEventId);

        AssertHost(Server, mapEventId, "ctrl-C", "ctrl-A");
        foreach (var client in Clients)
            AssertHost(client, mapEventId, "ctrl-C", "ctrl-A");
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            Assert.Equal(2, assignment.Epoch);
        });
    }

    [Fact]
    public void HeldElection_ElectsNobodyBeforeTheWaitEnds()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        Tick();

        AssertNoHost(mapEventId);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkBattleHostAssigned>());
    }

    [Fact]
    public void HeldElection_DoesNotElectASecondPlayerAfterTheBattleFinalizes()
    {
        var (mapEventId, partyIds) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.Resolve<BattleHostHandler>().PreferredHostWait = TimeSpan.Zero);
        GiveRoster(mapEventId, partyIds[0], 3);
        GiveRoster(mapEventId, partyIds[1], 3);
        GiveRoster(mapEventId, partyIds[2], 3);

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        AssertNoHost(mapEventId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var party = mapEvent.DefenderSide.Parties.Single();
            party.Party.MemberRoster.Clear();
            party.Update();
            Server.Resolve<IBattleTroopReserveBuilder>().ForgetParty(mapEvent, party);
        }, MapEventDisabledMethods);
        Tick();

        AssertNoHost(mapEventId);
        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
    }

    [Fact]
    public void DuplicateHeldRequest_KeepsItsMissionReadyPlace()
    {
        var (mapEventId, _) = SetupCoopBattle("ctrl-A", "ctrl-B", "ctrl-C");
        var clients = Clients.ToArray();
        SetPreferredHosts("ctrl-C");
        ConnectPeers(clients, "ctrl-A", "ctrl-B", "ctrl-C");
        Server.Call(() => Server.Resolve<BattleHostHandler>().PreferredHostWait = TimeSpan.Zero);

        EnterBattle(clients[0], mapEventId);
        EnterBattle(clients[1], mapEventId);
        MakeMissionReady(clients[0], mapEventId);
        Tick();

        AssertHost(Server, mapEventId, "ctrl-A", "ctrl-B");
    }

    // What the party-visibility handler does when a peer drops with its party still in the battle.
    private void Disconnect(EnvironmentInstance client, string controllerId, string mapEventId)
    {
        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().ClearPeer(client.NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this,
                new PlayerDisconnectedFromMapEvent(controllerId, Server.GetRegisteredObject<MapEvent>(mapEventId)));
        });
    }

    private string GetMapEventPartyId(string mapEventId, string partyId)
    {
        string? mepId = null;
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            var mep = Server.GetRegisteredObject<MapEvent>(mapEventId).FindMapEventParty(party.Party);
            if (mep != null) Assert.True(Server.ObjectManager.TryGetId(mep, out mepId));
        });
        return mepId!;
    }

    // A known roster, so the party is in the reserve grant whatever the harness rolled.
    private void GiveRoster(string mapEventId, string partyId, int troopCount)
    {
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId);
            var mep = Server.GetRegisteredObject<MapEvent>(mapEventId).FindMapEventParty(party.Party);
            var troop = Server.CreateRegisteredObject<CharacterObject>($"preferred_host_troop_{partyId}");
            mep.Party.MemberRoster.Clear();
            mep.Party.MemberRoster.AddToCounts(troop, troopCount);
            mep.Update();
        }, MapEventDisabledMethods);
    }

    private void Tick()
    {
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()));
    }

    private void SetPreferredHosts(params string[] controllerIds)
    {
        ModConfigProvider.LoadModConfig(new ModOptionsData { PreferredBattleHosts = controllerIds.ToList() });
    }

    private void ConnectPeers(EnvironmentInstance[] clients, params string[] controllerIds)
    {
        Server.Call(() =>
        {
            var playerManager = Server.Resolve<IPlayerManager>();
            for (int i = 0; i < controllerIds.Length; i++)
                playerManager.BindRegisteredPeer(controllerIds[i], clients[i].NetPeer);
        });
    }

    private void AssertNoHost(string mapEventId)
    {
        Server.Call(() => Assert.False(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out _)));
    }
}
