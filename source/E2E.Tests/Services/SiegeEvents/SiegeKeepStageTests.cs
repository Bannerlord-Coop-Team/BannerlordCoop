using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances;
using Common.Util;
using E2E.Tests.Services.MapEvents;
using E2E.Tests.Util;
using GameInterface.Services.Entity;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Tests.Utils;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using GameInterface.Services.SiegeEvents;
using GameInterface.Services.SiegeEvents.Messages;
using Common.Network;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Messages;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Settlements.Buildings;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.SiegeEvents;

/// <summary>
/// The keep stage after the walls of a player-led siege assault: both walls players get a place within vanilla's hall
/// limits, choose their squads, and the keep opens for both with only those squads and vanilla's hall defenders.
/// </summary>
public class SiegeKeepStageTests : MapEventTestBase
{
    private const int DefenderTroops = 30;
    private const int LeaderEscorts = 10;
    private const int JoinerEscorts = 3;

    public SiegeKeepStageTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void WallsPullBack_SeatsBothPlayersAndStartsTheKeepWithTheirSquads()
    {
        // Every real keep follows a walls mission on the same map event, whose start snapshot it must not reuse.
        var keep = OpenKeepStage(DefenderTroops, startWallsFirst: true);
        var clients = Clients.ToArray();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(keep.SettlementId, out var settlement));
            Assert.Equal(Settlement.SiegeState.InTheLordsHall, settlement.CurrentSiegeState);
        });
        var choosing = Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>()
            .Where(message => message.Phase == SiegeKeepPhase.Choosing).ToArray();
        Assert.Equal(2, choosing.Length);
        Assert.All(choosing, message => Assert.True(message.IsSeated));
        // 30 defenders put 27 in the hall, so 19 attacker places: 2 heroes and the 13 escorts both parties have.
        Assert.Equal(new[] { JoinerEscorts, LeaderEscorts }, choosing.Select(message => message.EscortAllowance).OrderBy(x => x));

        Server.SimulateMessage(clients[0].NetPeer, new NetworkSiegeKeepEntryRequest("leader-pick", keep.Battle.MapEventId,
            queryOnly: false, new[] { new TroopSelectionEntry(keep.LeaderCharacterId, 1), new TroopSelectionEntry(keep.EscortId, 5) }));
        var leaderReply = Reply("leader-pick");
        Assert.True(leaderReply.Accepted, leaderReply.Reason);
        Assert.False(leaderReply.IsLocked);

        Server.SimulateMessage(clients[1].NetPeer, new NetworkSiegeKeepEntryRequest("joiner-pick", keep.Battle.MapEventId,
            queryOnly: false, new[] { new TroopSelectionEntry(keep.EscortId, 2) }));
        var joinerReply = Reply("joiner-pick");
        Assert.True(joinerReply.Accepted, joinerReply.Reason);
        Assert.True(joinerReply.IsLocked);
        Assert.Equal(2, LockedSeats());

        StartKeepMission(keep, expectedStarts: 2);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
            var reserves = Server.Resolve<IBattleTroopReserveBuilder>();
            Assert.Equal(6, OwnedEntries(reserves.GetOwnedReserves(mapEvent, "keep-leader", isHost: true), BattleSideEnum.Attacker));
            Assert.Equal(3, OwnedEntries(reserves.GetOwnedReserves(mapEvent, "keep-joiner", isHost: false), BattleSideEnum.Attacker));
            Assert.Equal(27, OwnedEntries(reserves.GetOwnedReserves(mapEvent, "keep-leader", isHost: true), BattleSideEnum.Defender));
            Assert.Contains(keep.JoinerCharacterId, reserves.GetOwnedReserves(mapEvent, "keep-joiner", isHost: false)
                .Single(side => side.Side == BattleSideEnum.Attacker).Parties.Single().Entries
                .Select(entry => entry.CharacterId));
        }, keep.DisabledMethods);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Keep_SeatedPlayerLeavingTheWallsCanRetryUntilTheyEnterTheKeep(bool leaderAlreadyEntered)
    {
        var keep = OpenKeepStage(DefenderTroops, startWallsFirst: true, openStage: false);
        var mapEventId = keep.Battle.MapEventId;
        var leader = Clients.First();
        var joiner = Clients.Last();
        Server.Call(() =>
        {
            Server.SimulateMessage(joiner.NetPeer, new NetworkMissionEntered("keep-joiner", mapEventId, 1));
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new AuthoritativeSiegeKeepRequested(mapEventId, 1));
            ((SiegeKeepStage)Server.Resolve<ISiegeKeepStage>()).UtcNow = () => DateTime.UtcNow.AddSeconds(91);
            broker.Publish(this, new CampaignTick());
        }, keep.DisabledMethods);
        Assert.Equal(2, LockedSeats());
        if (leaderAlreadyEntered)
        {
            StartKeepMission(keep, expectedStarts: 2);
            Server.SimulateMessage(leader.NetPeer, new NetworkMissionEntered("keep-leader", mapEventId, 1));
            Server.SimulateMessage(joiner.NetPeer, new NetworkMissionLeft("keep-joiner", mapEventId));
        }
        else
        {
            // Both messages arrive before the next frame. The walls empty while the keep leader is loading.
            Server.SimulateMessage(leader.NetPeer, new NetworkBattleStartRequest("keep-start",
                (int)BattleStartMode.Mission, mapEventId, keep.Battle.AttackerPartyId), markGameThread: false);
            Server.SimulateMessage(joiner.NetPeer, new NetworkMissionLeft("keep-joiner", mapEventId), markGameThread: false);
            Assert.DoesNotContain(Server.NetworkSentMessages.GetMessages<NetworkStartSiegeMission>(), start => start.IsLordsHall);
            var membership = Server.Resolve<IMissionManager>();
            Assert.True(membership.TryGetControllers(mapEventId, out var walls));
            Assert.Equal("keep-joiner", Assert.Single(walls));

            Server.Call(() => Server.PumpGameThread(), MissionStartMethods(keep));
            Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>(),
                reply => reply.RequestId == "keep-start").Accepted);
            Assert.False(membership.TryGetControllers(mapEventId, out _));
            Server.SimulateMessage(leader.NetPeer, new NetworkMissionEntered("keep-leader", mapEventId, 1));
        }
        var opening = Assert.Single(joiner.InternalMessages.GetMessages<NetworkStartSiegeMission>(), start => start.IsLordsHall);
        joiner.InternalMessages.Clear();
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IPlayerManager>().TryGetPlayer("keep-joiner", out var player));
            bool Request(string id)
            {
                Server.SimulateMessage(joiner.NetPeer, new NetworkBattleStartRequest(id,
                    (int)BattleStartMode.Mission, mapEventId, player.MobilePartyId));
                return Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>(),
                    reply => reply.RequestId == id).Accepted;
            }

            Assert.True(Request("missed-keep"));
            var retry = Assert.Single(joiner.InternalMessages.GetMessages<NetworkStartSiegeMission>());
            Assert.True(retry.IsLordsHall);
            Assert.False(retry.IsLateJoin);
            Assert.Equal(opening.WoundedEntryPartyId, retry.WoundedEntryPartyId);
            Assert.Equal(opening.WallHitPointRatios, retry.WallHitPointRatios);

            Server.SimulateMessage(joiner.NetPeer, new NetworkMissionEntered("keep-joiner", mapEventId, 2));
            Assert.True(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out var members));
            Assert.Equal(new[] { "keep-joiner", "keep-leader" }, members.OrderBy(id => id));
            Assert.True(Request("already-entered"));
            Server.SimulateMessage(joiner.NetPeer, new NetworkMissionLeft("keep-joiner", mapEventId));
            Assert.False(Request("return"));
        }, keep.DisabledMethods);

        Assert.Single(leader.InternalMessages.GetMessages<NetworkStartSiegeMission>(), start => start.IsLordsHall);
        Assert.Single(joiner.InternalMessages.GetMessages<NetworkStartSiegeMission>());
    }

    // A walls member's early pull-back apply reaches the server before the results, which must not move the map event
    // off None, otherwise the keep can't open and the walls end as an attacker victory.
    [Fact]
    public void WallsResultsAfterAnEarlyPullBackApply_OpenTheKeepStage()
    {
        var keep = OpenKeepStage(DefenderTroops, openStage: false);
        var clients = Clients.ToArray();
        var controllers = new[] { "keep-leader", "keep-joiner" };
        for (var index = 0; index < clients.Length; index++)
        {
            var client = clients[index];
            var controllerId = controllers[index];
            client.Call(() =>
            {
                client.Resolve<IControllerIdProvider>().SetControllerId(controllerId);
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
                var broker = client.Resolve<IMessageBroker>();
                broker.Publish(this, new PlayerEnteredBattle(mapEvent));
                broker.Publish(this, new BattleMissionReady(keep.Battle.MapEventId));
            });
            Server.SimulateMessage(client.NetPeer, new NetworkMissionEntered(controllerId, keep.Battle.MapEventId, 0));
        }

        for (var index = 0; index < clients.Length; index++)
        {
            var client = clients[index];
            var sendEarlyApply = index == 0;
            client.Call(() =>
            {
                Assert.True(client.Resolve<IBattleHostRegistry>().TryGet(keep.Battle.MapEventId, out var assignment));
                var network = client.Resolve<INetwork>();
                if (sendEarlyApply)
                    network.SendAll(new NetworkChangeBattleState(keep.Battle.MapEventId, BattleState.DefenderPullBack,
                        assignment.Epoch));
                network.SendAll(new NetworkBattleResultReady(keep.Battle.MapEventId, BattleState.DefenderPullBack,
                    assignment.Epoch));
            }, keep.DisabledMethods);
        }

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(keep.SettlementId, out var settlement));
            Assert.Equal(Settlement.SiegeState.InTheLordsHall, settlement.CurrentSiegeState);
        });
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>()
            .Count(message => message.Phase == SiegeKeepPhase.Choosing && message.IsSeated));
    }

    // A walls peer's own pull-back can reach the server after the keep opened. Applying it there would end the assault,
    // so every Attack on the keep would be refused as no longer open.
    [Fact]
    public void LatePullBackApplyAfterTheKeepOpened_LeavesTheKeepOpenForAttack()
    {
        var keep = OpenKeepStage(DefenderTroops);
        var clients = Clients.ToArray();

        Server.Call(() => Server.SimulateMessage(clients[1].NetPeer,
            new NetworkChangeBattleState(keep.Battle.MapEventId, BattleState.DefenderPullBack, 1)), keep.DisabledMethods);
        Server.SimulateMessage(clients[0].NetPeer, new NetworkSiegeKeepEntryRequest("query-after-late-apply",
            keep.Battle.MapEventId, queryOnly: true, Array.Empty<TroopSelectionEntry>()));

        var reply = Reply("query-after-late-apply");
        Assert.True(reply.Accepted, reply.Reason);
        Assert.Equal(LeaderEscorts, reply.EscortAllowance);
    }

    // Players who never answer before the selection window ends bring vanilla's suggested squad, sized to the escort
    // places their seat got: 10 defenders give 7 places, so 5 escorts shared 3 and 2.
    [Fact]
    public void SelectionDeadline_LocksTheRosterWithSuggestedSquadsWithinEachShare()
    {
        var keep = OpenKeepStage(defenders: 10);

        Server.Call(() =>
        {
            ((SiegeKeepStage)Server.Resolve<ISiegeKeepStage>()).UtcNow = () => DateTime.UtcNow.AddSeconds(91);
            Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
        });

        Assert.Equal(2, LockedSeats());
        StartKeepMission(keep, expectedStarts: 2);
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
            var reserves = Server.Resolve<IBattleTroopReserveBuilder>();
            Assert.Equal(4, OwnedEntries(reserves.GetOwnedReserves(mapEvent, "keep-leader", isHost: true), BattleSideEnum.Attacker));
            Assert.Equal(3, OwnedEntries(reserves.GetOwnedReserves(mapEvent, "keep-joiner", isHost: false), BattleSideEnum.Attacker));
        }, keep.DisabledMethods);
    }

    // With every walls player gone nobody can lead the keep, so the walls end the way an AI-led assault does.
    [Fact]
    public void NoConnectedAttackingPlayer_ConcludesTheWallsAsAnAttackerVictory()
    {
        var conclusions = new List<AuthoritativeBattleConclusionRequested>();
        Server.Call(() => Server.Resolve<IMessageBroker>().Subscribe<AuthoritativeBattleConclusionRequested>(
            payload => conclusions.Add(payload.What)));
        var keep = OpenKeepStage(DefenderTroops, openStage: false);
        var clients = Clients.ToArray();

        Server.Call(() =>
        {
            var players = Server.Resolve<IPlayerManager>();
            players.ClearPeer(clients[0].NetPeer);
            players.ClearPeer(clients[1].NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this,
                new AuthoritativeSiegeKeepRequested(keep.Battle.MapEventId, 1));
        }, keep.DisabledMethods);

        Assert.Equal(BattleState.AttackerVictory, Assert.Single(conclusions).BattleState);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>());
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(keep.SettlementId, out var settlement));
            Assert.Equal(Settlement.SiegeState.OnTheWalls, settlement.CurrentSiegeState);
        });
    }

    // A single defender leaves one attacker place, so the siege leader goes in alone and the joiner watches.
    [Fact]
    public void SingleHallPlace_SeatsOnlyTheSiegeLeader()
    {
        var keep = OpenKeepStage(defenders: 1);
        var clients = Clients.ToArray();

        var choosing = Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>()
            .Where(message => message.Phase == SiegeKeepPhase.Choosing).ToArray();
        Assert.Single(choosing, message => message.IsSeated);
        Assert.Single(choosing, message => !message.IsSeated);

        Server.SimulateMessage(clients[0].NetPeer, new NetworkSiegeKeepEntryRequest("leader-alone", keep.Battle.MapEventId,
            queryOnly: false, Array.Empty<TroopSelectionEntry>()));
        Assert.True(Reply("leader-alone").IsLocked);
        StartKeepMission(keep, expectedStarts: 1);
    }

    // A seated player who leaves while the others choose gives up the seat, and the keep starts for those still here.
    [Fact]
    public void SeatedPlayerLeavingWhileChoosing_StartsTheKeepForThePlayersStillHere()
    {
        var keep = OpenKeepStage(DefenderTroops);
        var clients = Clients.ToArray();

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().ClearPeer(clients[1].NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
        }, keep.DisabledMethods);

        Server.SimulateMessage(clients[0].NetPeer, new NetworkSiegeKeepEntryRequest("leader-after-leave",
            keep.Battle.MapEventId, queryOnly: false, new[] { new TroopSelectionEntry(keep.LeaderCharacterId, 1) }));
        Assert.True(Reply("leader-after-leave").IsLocked);
        Assert.Equal(1, LockedSeats());
        StartKeepMission(keep, expectedStarts: 1);
    }

    // When the only seated player leaves, nobody is left to lead the keep and the players still watching hear it closed.
    [Fact]
    public void LastSeatedPlayerLeaving_ClosesTheStage()
    {
        var keep = OpenKeepStage(defenders: 1);
        var clients = Clients.ToArray();

        Server.Call(() =>
        {
            Server.Resolve<IPlayerManager>().ClearPeer(clients[0].NetPeer);
            Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
            Assert.False(Server.Resolve<ISiegeKeepRoster>().IsOpen(mapEvent));
        }, keep.DisabledMethods);

        var closed = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>(),
            message => message.Phase == SiegeKeepPhase.Closed);
        Assert.False(closed.IsSeated);
    }

    // A later assault on a siege already in the hall has no walls mission to report a pull-back, so Attack opens the keep.
    [Fact]
    public void AttackQueryInTheHall_OpensTheKeepStage()
    {
        var keep = OpenKeepStage(DefenderTroops, openStage: false);
        var clients = Clients.ToArray();
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<Settlement>(keep.SettlementId, out var settlement));
            settlement.CurrentSiegeState = Settlement.SiegeState.InTheLordsHall;
        }, keep.DisabledMethods);

        Server.SimulateMessage(clients[0].NetPeer, new NetworkSiegeKeepEntryRequest("hall-query", keep.Battle.MapEventId,
            queryOnly: true, Array.Empty<TroopSelectionEntry>()));

        var reply = Reply("hall-query");
        Assert.True(reply.Accepted, reply.Reason);
        Assert.Equal(LeaderEscorts, reply.EscortAllowance);
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>()
            .Count(message => message.Phase == SiegeKeepPhase.Choosing));
    }

    // The client side of the stage: choosing clears the walls' local pull-back, and a seated lock asks for the keep.
    [Fact]
    public void ClientPhaseChanges_ResetTheWallsResultAndRequestTheKeepMission()
    {
        var keep = OpenKeepStage(DefenderTroops);
        var client = Clients.First();
        MobileParty previousMainParty = null!;
        client.Call(() =>
        {
            previousMainParty = Campaign.Current.MainParty;
            Assert.True(client.ObjectManager.TryGetObject<MobileParty>(keep.Battle.AttackerPartyId, out var party));
            Assert.True(client.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
            Assert.Same(mapEvent, party.MapEvent);
            Campaign.Current.MainParty = party;
            mapEvent._battleState = BattleState.DefenderPullBack;
        });

        try
        {
            client.SimulateMessage(this, new NetworkSiegeKeepPhaseChanged(keep.Battle.MapEventId,
                SiegeKeepPhase.Choosing, true, LeaderEscorts, 90));
            client.Call(() =>
            {
                Assert.True(client.ObjectManager.TryGetObject<MapEvent>(keep.Battle.MapEventId, out var mapEvent));
                Assert.Equal(BattleState.None, mapEvent.BattleState);
            });

            client.SimulateMessage(this, new NetworkSiegeKeepPhaseChanged(keep.Battle.MapEventId,
                SiegeKeepPhase.Locked, true, LeaderEscorts, 0));
            var start = Assert.Single(client.NetworkSentMessages.GetMessages<NetworkBattleStartRequest>());
            Assert.Equal(keep.Battle.MapEventId, start.MapEventId);
            Assert.Equal((int)BattleStartMode.Mission, start.Mode);
        }
        finally
        {
            client.Call(() => Campaign.Current.MainParty = previousMainParty);
        }
    }

    private sealed record KeepStage(MapEventContext Battle, string SettlementId, string EscortId,
        string LeaderCharacterId, string JoinerCharacterId, List<MethodBase> DisabledMethods);

    // Two attacking players at a besieged town whose walls just fell back, with the keep stage opened by the server.
    private KeepStage OpenKeepStage(int defenders, bool startWallsFirst = false, bool openStage = true)
    {
        var battle = CreateServerMapEvent();
        var leaderHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        RegisterAsPlayerParty("keep-leader", leaderHeroId, battle.AttackerPartyId);
        var joiner = CreatePlayerHeroParty("keep-joiner");
        JoinServerPartyToSide(battle.MapEventId, joiner.partyId, BattleSideEnum.Attacker);
        var escortId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var defenderTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        var clients = Clients.ToArray();
        TestEnvironment.ConnectRegisteredPlayer(clients[0], "keep-leader");
        TestEnvironment.ConnectRegisteredPlayer(clients[1], "keep-joiner");
        string settlementId = null!, leaderCharacterId = null!, joinerCharacterId = null!;
        var disabledMethods = MapEventDisabledMethods.Concat(SiegeCreationDisabledMethods).ToList();

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(battle.AttackerPartyId, out var leaderParty));
            var settlement = CreateBesiegedSettlement(leaderParty);
            Assert.True(Server.ObjectManager.TryGetId(settlement, out settlementId));
            mapEvent.SetBattleType(MapEvent.BattleTypes.Siege);
            mapEvent.SetMapEventSettlement(settlement);
            EnsureLordsHallModel();

            // The fixture party comes with troops of its own, so the hall sees exactly these defenders.
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(battle.DefenderPartyId, out var defenderParty));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(defenderTroopId, out var defenderTroop));
            defenderParty.MemberRoster.Clear();
            defenderParty.MemberRoster.AddToCounts(defenderTroop, defenders);

            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(escortId, out var escort));
            leaderCharacterId = PreparePlayer("keep-leader", escort, LeaderEscorts);
            joinerCharacterId = PreparePlayer("keep-joiner", escort, JoinerEscorts);
            // The reserves flatten each battle party's own roster, which the seeding above did not refresh.
            foreach (var party in mapEvent.InvolvedParties)
                mapEvent.FindMapEventParty(party)?.Update();
        }, disabledMethods);

        var keep = new KeepStage(battle, settlementId, escortId, leaderCharacterId, joinerCharacterId, disabledMethods);
        if (startWallsFirst)
        {
            StartMission(keep, "walls-start");
            Assert.All(Server.NetworkSentMessages.GetMessages<NetworkStartSiegeMission>(),
                start => Assert.False(start.IsLordsHall));
        }

        if (openStage)
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this,
                new AuthoritativeSiegeKeepRequested(battle.MapEventId, 1)), disabledMethods);
        return keep;
    }

    // The leader asks for the keep mission, which the server opens for every seated player.
    private void StartKeepMission(KeepStage keep, int expectedStarts)
    {
        StartMission(keep, "keep-start");
        Assert.Equal(expectedStarts, Server.NetworkSentMessages.GetMessages<NetworkStartSiegeMission>()
            .Count(start => start.IsLordsHall));
    }

    private static IEnumerable<MethodBase> MissionStartMethods(KeepStage keep) => keep.DisabledMethods
        .Append(AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization)));

    private void StartMission(KeepStage keep, string requestId)
    {
        Server.Call(() => Server.SimulateMessage(Clients.First().NetPeer, new NetworkBattleStartRequest(requestId,
            (int)BattleStartMode.Mission, keep.Battle.MapEventId, keep.Battle.AttackerPartyId)), MissionStartMethods(keep));
        Assert.True(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>(),
            reply => reply.RequestId == requestId).Accepted);
    }

    private int LockedSeats() => Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepPhaseChanged>()
        .Count(message => message.Phase == SiegeKeepPhase.Locked && message.IsSeated);

    private NetworkSiegeKeepEntryReply Reply(string requestId) =>
        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkSiegeKeepEntryReply>(),
            reply => reply.RequestId == requestId);

    private static int OwnedEntries(IReadOnlyList<SideReserve> reserves, BattleSideEnum side) =>
        reserves.Single(reserve => reserve.Side == side).Parties.Sum(party => party.Entries.Length);

    // A besieged town with a lord's hall, as the keep reads it.
    private static Settlement CreateBesiegedSettlement(MobileParty besieger)
    {
        var settlement = GameObjectCreator.CreateInitializedObject<Settlement>();
        using (new AllowedThread())
        {
            CreateReplicableSiegeEvent(settlement, besieger);
            settlement.Town = ObjectHelper.SkipConstructor<Town>();
            settlement.Town.Buildings = new MBList<Building>();
            settlement.LocationComplex = new LocationComplex();
            settlement.LocationComplex._locations.Add("lordshall", new Location(
                "lordshall", new TextObject("Lord's hall"), new TextObject("Lord's hall"), 0, true, false,
                "CanAlways", "CanAlways", "CanAlways", "CanAlways",
                new[] { "e2e_hall", "e2e_hall", "e2e_hall", "e2e_hall" }, settlement.LocationComplex));
        }
        return settlement;
    }

    // The harness campaign has no hall model, which the keep reads for vanilla's limits.
    private static void EnsureLordsHallModel()
    {
        if (Campaign.Current.Models?.SiegeLordsHallFightModel != null) return;

        var models = Campaign.Current.Models?.GetGameModels().ToList() ?? new List<GameModel>();
        models.Add(new DefaultSiegeLordsHallFightModel());
        Campaign.Current._gameModels = new GameModels(models);
    }

    // Gives the player its real hero character id, a healthy hero, and escorts in its party.
    private string PreparePlayer(string controllerId, CharacterObject escort, int escorts)
    {
        var players = Server.Resolve<IPlayerManager>();
        Assert.True(players.TryGetPlayer(controllerId, out var player));
        Assert.True(Server.ObjectManager.TryGetObject<Hero>(player.HeroId, out var hero));
        Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(player.MobilePartyId, out var party));
        Assert.True(Server.ObjectManager.TryGetId(hero.CharacterObject, out var characterId));
        Assert.True(players.ReplacePlayer(player,
            new Player(player.ControllerId, player.HeroId, player.MobilePartyId, player.ClanId, characterId)));
        hero.HitPoints = 100;
        party.IsActive = true;
        party.MemberRoster.Clear();
        party.MemberRoster.AddToCounts(hero.CharacterObject, 1);
        party.MemberRoster.AddToCounts(escort, escorts);
        return characterId;
    }
}
