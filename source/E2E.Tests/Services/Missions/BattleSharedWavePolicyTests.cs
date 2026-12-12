using System;
using System.Collections.Generic;
using System.Linq;
using Common.Messaging;
using Common.Network;
using Common.Util;
using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Missions.Battles;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// #2927: every owner sizes its native spawn phases from the same server-authored battle size and side totals,
/// so the reinforcement policy must not read a client-local option either. Bannerlord's "Reinforcement Waves"
/// option (3, 4, 5 or unlimited) caps a phase's lifetime spawn count, so a client set to 3 waves stranded its
/// owned reserves (ShoT_UP: 671 owned, 200 initial, three 100-troop waves, 171 never fielded) while another
/// owner in the same battle fielded everything. These tests run the handler's real joint Init through the
/// native <see cref="DefaultBattleMissionAgentSpawnLogic.Init"/> with each local option.
/// </summary>
public class BattleSharedWavePolicyTests : MissionTestEnvironment
{
    private const int UnlimitedWaveOptionIndex = 3;
    private const int DefenderSideTotal = 654;
    private const int AttackerOwned = 671;
    private const int ServerBattleSize = 400;

    public BattleSharedWavePolicyTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(0)] // 3 waves
    [InlineData(1)] // 4 waves
    [InlineData(2)] // 5 waves
    [InlineData(UnlimitedWaveOptionIndex)]
    public void LocalReinforcementWaveOption_DoesNotStrandOwnedReserves(int localWaveOptionIndex)
    {
        var phases = RunJointInitWithLocalWaveOption(localWaveOptionIndex);

        // The attacker owner fields its whole reserve over the battle: its initial share now, the rest as waves.
        var attacker = phases[(int)BattleSideEnum.Attacker][0];
        Assert.Equal(AttackerOwned, attacker.TotalSpawnNumber);
        Assert.Equal(attacker.TotalSpawnNumber, attacker.InitialSpawnNumber + attacker.RemainingSpawnNumber);
        Assert.InRange(attacker.InitialSpawnNumber, 1, ServerBattleSize);
    }

    [Fact]
    public void OwnersWithDifferentLocalWaveOptions_ComputeTheSameQuotas()
    {
        var threeWaves = RunJointInitWithLocalWaveOption(0);
        var unlimited = RunJointInitWithLocalWaveOption(UnlimitedWaveOptionIndex);

        foreach (var side in new[] { BattleSideEnum.Defender, BattleSideEnum.Attacker })
        {
            var a = threeWaves[(int)side][0];
            var b = unlimited[(int)side][0];
            Assert.Equal(b.TotalSpawnNumber, a.TotalSpawnNumber);
            Assert.Equal(b.InitialSpawnNumber, a.InitialSpawnNumber);
            Assert.Equal(b.RemainingSpawnNumber, a.RemainingSpawnNumber);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(21, true)]
    public void EmptyLocalDefenderReserve_FinalizesBothMissionsOnlyWhenServerConfirmsNoDefenders(
        int defenderTotal, bool replyAfterStart)
    {
        var (host, peer) = (Clients.First(), Clients.Last());
        bool noDefenders = defenderTotal == 0;
        var (battleId, partyIds) = noDefenders
            ? SetupCoopBattle("host", "unconnected-defender", "ally")
            : SetupCoopBattle("host", "defender");
        string peerId = noDefenders ? "ally" : "defender";
        SetControllerId(peer, peerId);
        SetDefenderRoster(battleId, defenderTotal);

        using (var fixture = new MissionEngineFixture())
        {
            var peerMission = EnterFieldMission(fixture, peer, peerId, partyIds.Last(), battleId);
            // Both clients share the supplier registry in-process. Discard the peer's buffered reply.
            CoopTroopSupplierRegistry.ClearBattle(battleId);
            var hostMission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
            try
            {
                RunHostSpawn(host, hostMission, battleId, defenderTotal, replyAfterStart);
                Server.Call(() =>
                {
                    Assert.Equal(!noDefenders, Server.ObjectManager.TryGetObject<MapEvent>(battleId, out _));
                    foreach (var id in partyIds)
                        Assert.Equal(noDefenders, Server.GetRegisteredObject<MobileParty>(id).MapEvent == null);
                });
                Assert.Equal(noDefenders ? 2 : 0, Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>().Count());
                Assert.Equal(noDefenders, hostMission.EndMissionCalled);
                Assert.Equal(noDefenders, peerMission.EndMissionCalled);
                if (!noDefenders) return;
            }
            finally
            {
                // The headless engine records EndMission. Drive the real leave callbacks before returning to the map.
                foreach (var client in Clients)
                    LeaveFieldMission(client);
            }
        }

        foreach (var client in Clients)
        {
            Assert.Single(client.NetworkSentMessages.GetMessages<NetworkMissionLeft>());
            client.Call(() =>
            {
                client.Resolve<IMessageBroker>().Publish(this, new CampaignTick());
                Assert.False(client.ObjectManager.TryGetObject<MapEvent>(battleId, out _));
                Assert.Null(MobileParty.MainParty.MapEvent);
            });
        }
    }

    [Fact]
    public void FitDefendersJoinBeforeZeroReserveAbort_HostSizesFromTheDelayedRefresh()
    {
        var (battleId, partyIds) = SetupCoopBattle("host", "unconnected-defender");
        SetDefenderRoster(battleId, 0);
        var latePartyId = CreateRegisteredObject<MobileParty>();
        var secondPartyId = CreateRegisteredObject<MobileParty>();
        var troopId = CreateRegisteredObject<CharacterObject>();
        var host = Clients.First();
        using var fixture = new MissionEngineFixture();
        using var engine = new HeadlessSpawnEngine();
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        var mission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
        try
        {
            var (handler, defender) = CreateHostSpawnHandler(host, mission, battleId);
            MakeMissionReady(host, battleId);
            host.Call(handler.AfterStart);
            Assert.True(defender.IsPopulated);

            var router = host.Resolve<TestNetworkRouter>();
            router.PauseLink(Server.NetPeer, host.NetPeer);
            try
            {
                JoinDefenders(latePartyId, 21);
                Assert.Equal(0, defender.SideTotalTroops);
                host.Call(() => handler.OnMissionTick(0.1f), MapEventDisabledMethods);
                host.Call(() => handler.OnMissionTick(0.1f), MapEventDisabledMethods);
                Assert.Single(Server.InternalMessages.GetMessages<NetworkMapEventFinalizeAttempted>());
                Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(battleId, out _)));
                Assert.False(handler.IsSized);
            }
            finally
            {
                router.ResumeLink(Server.NetPeer, host.NetPeer);
                host.Call(() => router.RunUntilIdle(), MapEventDisabledMethods);
            }

            // The first refresh permits deployment. Deliver another while native Init still uses the first pair.
            router.PauseLink(Server.NetPeer, host.NetPeer);
            try
            {
                JoinDefenders(secondPartyId, 42);
                Assert.Equal(21, defender.SideTotalTroops);
                engine.DuringInit(() =>
                {
                    Assert.Equal(21, handler._missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber);
                    router.ResumeLink(Server.NetPeer, host.NetPeer);
                    router.RunUntilIdle();
                });
                host.Call(() => handler.OnMissionTick(0.1f), MapEventDisabledMethods);
                Assert.Equal(42, defender.SideTotalTroops);
            }
            finally
            {
                router.ResumeLink(Server.NetPeer, host.NetPeer);
            }

            Assert.True(handler.IsSized);
            Assert.Equal(42, handler._missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber);
            host.Call(() => handler.OnMissionTick(0.1f));
            Assert.Equal(42, handler._missionAgentSpawnLogic.DefenderActivePhase.TotalSpawnNumber);
            Assert.False(mission.EndMissionCalled);
            Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());

            void JoinDefenders(string partyId, int expectedTotal)
            {
                Server.Call(() =>
                {
                    var battle = Server.GetRegisteredObject<MapEvent>(battleId);
                    var party = Server.GetRegisteredObject<MobileParty>(partyId);
                    party.MemberRoster.Clear();
                    party.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 21);
                    party.Party.MapEventSide = battle.DefenderSide;
                }, MapEventDisabledMethods);

                Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkBattleTroopReserve>(),
                    reply => reply.Side == (int)BattleSideEnum.Defender && reply.SideTotalTroops == expectedTotal);
            }
        }
        finally
        {
            LeaveFieldMission(host);
        }
    }

    [Fact]
    public void AllyReclaimsReserveDuringInit_HostCanSupplyItsInitialQuota()
    {
        var (battleId, partyIds) = SetupCoopBattle("host", "offline-defender", "returning-ally");
        SetDefenderRoster(battleId, 21);
        var (host, ally) = (Clients.First(), Clients.Last());
        SetControllerId(ally, "returning-ally");
        using var fixture = new MissionEngineFixture();
        using var engine = new HeadlessSpawnEngine();
        CoopTroopSupplierRegistry.ClearBattle(battleId);
        var mission = EnterFieldMission(fixture, host, "host", partyIds[0], battleId);
        var router = host.Resolve<TestNetworkRouter>();
        try
        {
            var (handler, _) = CreateHostSpawnHandler(host, mission, battleId);
            MakeMissionReady(host, battleId);
            var attacker = CoopTroopSupplierRegistry.GetSuppliers(battleId)
                .Single(supplier => supplier.Side == BattleSideEnum.Attacker);
            int combined = attacker.TotalTroops;
            int own = attacker.GetRemainingForParty(attacker.PlayerPartyId);
            Assert.InRange(own, 1, combined - 1);

            // Hold the ally's reply too because both clients share a supplier registry in this fixture.
            router.PauseLink(Server.NetPeer, host.NetPeer);
            router.PauseLink(Server.NetPeer, ally.NetPeer);
            Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer("returning-ally", ally.NetPeer));
            EnterBattle(ally, battleId, missionReady: false);
            Assert.Equal(combined, attacker.TotalTroops);

            engine.DuringInit(() =>
            {
                router.ResumeLink(Server.NetPeer, host.NetPeer);
                router.RunUntilIdle();
            });
            host.Call(handler.AfterStart, MapEventDisabledMethods);
            Assert.True(handler.IsSized);
            Assert.Equal(combined, attacker.SideTotalTroops);
            Assert.Equal(own, attacker.TotalTroops);
            host.Call(() => handler.OnMissionTick(0.1f), MapEventDisabledMethods);

            var phase = handler._missionAgentSpawnLogic.AttackerActivePhase;
            Assert.InRange(phase.InitialSpawnNumber, 1, attacker.NumTroopsNotSupplied);
            Assert.Equal(own, phase.TotalSpawnNumber);
        }
        finally
        {
            router.ResumeLink(Server.NetPeer, host.NetPeer);
            LeaveFieldMission(host);
            CoopTroopSupplierRegistry.ClearBattle(battleId);
            router.ResumeLink(Server.NetPeer, ally.NetPeer);
        }
    }

    private void SetDefenderRoster(string battleId, int defenderTotal)
    {
        var troopId = CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MapEvent>(battleId).DefenderSide.Parties.Single();
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            party.Party.MemberRoster.Clear();
            party.Party.MemberRoster.AddToCounts(troop, 21, woundedCount: 21 - defenderTotal);
            party.Update();
        });
    }

    private static void LeaveFieldMission(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Mission.Current.GetMissionBehavior<CoopBattleController>().OnEndMissionInternal();
            Mission.Current.GetMissionBehavior<BattleResultReadyLogic>().OnEndMissionInternal();
        });
    }

    private static (CoopBattleMissionSpawnHandler handler, CoopTroopSupplier defender) CreateHostSpawnHandler(
        EnvironmentInstance host, MockMission mission, string battleId)
    {
        var budget = new BattleAgentBudget();
        var defender = new CoopTroopSupplier(battleId, BattleSideEnum.Defender, host.ObjectManager, budget);
        var attacker = new CoopTroopSupplier(battleId, BattleSideEnum.Attacker, host.ObjectManager, budget);
        CoopTroopSupplierRegistry.Register(defender);
        CoopTroopSupplierRegistry.Register(attacker);
        Assert.True(attacker.IsPopulated);
        Assert.False(defender.IsPopulated);

        var handler = new CoopBattleMissionSpawnHandler(defender, attacker,
            host.Resolve<IMessageBroker>(), BattleSideEnum.Attacker)
        {
            Mission = mission.Shell,
            _missionAgentSpawnLogic = CreateSpawnLogic(mission.Shell),
        };
        host.Call(() => handler._mapEvent = host.GetRegisteredObject<MapEvent>(battleId));
        return (handler, defender);
    }

    private void RunHostSpawn(EnvironmentInstance host, MockMission mission, string battleId,
        int defenderTotal, bool replyAfterStart)
    {
        using var engine = new HeadlessSpawnEngine();
        var (handler, defender) = CreateHostSpawnHandler(host, mission, battleId);
        host.Call(() =>
        {
            if (!replyAfterStart) return;
            handler.AfterStart();
            handler.OnMissionTick(0.1f);
            Assert.False(handler.IsSized);
            Assert.False(mission.EndMissionCalled);
        });

        MakeMissionReady(host, battleId);
        AssertHost(Server, battleId, "host");
        Assert.True(defender.IsPopulated);
        Assert.Equal(defenderTotal, defender.SideTotalTroops);
        Assert.Equal(0, defender.TotalTroops);
        host.Call(() =>
        {
            if (!replyAfterStart) handler.AfterStart();
            handler.OnMissionTick(0.1f);
            Assert.Equal(defenderTotal > 0, handler.IsSized);
        }, MapEventDisabledMethods);
    }

    private MockMission EnterFieldMission(MissionEngineFixture fixture, EnvironmentInstance client,
        string controllerId, string partyId, string battleId)
    {
        Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
        MockMission mission = null!;
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            Assert.NotNull(MobileParty.MainParty.MapEvent);
            mission = fixture.CreateMission(client);
            mission.Shell.CurrentState = Mission.State.Continuing;
            var controller = client.Resolve<CoopBattleController>();
            controller.Mission = mission.Shell;
            mission.Shell.MissionBehaviors.Add(controller);
            mission.Shell.MissionBehaviors.Add(new BattleResultReadyLogic(controller.ResultCommitter,
                controller.SiegeEngineStateReporter, client.Resolve<IMessageBroker>(), controller.Session,
                controller.Deployment, client.Resolve<INetwork>()) { Mission = mission.Shell });
        });
        EnterBattle(client, battleId, missionReady: false);
        return mission;
    }

    private List<MissionSpawnPhase>[] RunJointInitWithLocalWaveOption(int localWaveOptionIndex)
    {
        List<MissionSpawnPhase>[] phases = null;
        var client = Clients.First();
        client.Call(() =>
        {
            using var fixture = new MissionEngineFixture();
            using var engine = new HeadlessSpawnEngine();
            var mission = fixture.CreateMission(client);
            int previousOption = BannerlordConfig.ReinforcementWaveCount;
            try
            {
                BannerlordConfig.ReinforcementWaveCount = localWaveOptionIndex;
                phases = RunJointInit(client.ObjectManager, mission.Shell);
            }
            finally
            {
                BannerlordConfig.ReinforcementWaveCount = previousOption;
            }
        });
        return phases;
    }

    /// <summary>
    /// The client owns the whole attacker side (ShoT_UP's shape); the defender side is owned by another client,
    /// so this one holds an empty defender reserve that still carries the server's side total.
    /// </summary>
    private static List<MissionSpawnPhase>[] RunJointInit(IObjectManager objectManager, Mission mission)
    {
        var defender = new CoopTroopSupplier("M2927", BattleSideEnum.Defender, objectManager, new BattleAgentBudget());
        var attacker = new CoopTroopSupplier("M2927", BattleSideEnum.Attacker, objectManager, new BattleAgentBudget());
        var entries = Enumerable.Range(0, AttackerOwned)
            .Select(i => new TroopReserveEntry(1000 + i, "unresolvable-character", formationClass: 0))
            .ToArray();
        attacker.SetReserve(new[] { new PartyReserve("attacker-party", 0, entries, isReceiverPlayerParty: true) },
            sideTotal: AttackerOwned, playerOwnedParties: 1, authoritativeBattleSize: ServerBattleSize,
            snapshotRevision: 1);
        defender.SetReserve(Array.Empty<PartyReserve>(), sideTotal: DefenderSideTotal, playerOwnedParties: 1,
            authoritativeBattleSize: ServerBattleSize, snapshotRevision: 1);

        var spawnLogic = CreateSpawnLogic(mission);
        var handler = new CoopBattleMissionSpawnHandler(defender, attacker, null, BattleSideEnum.Attacker);
        AccessTools.Field(typeof(CoopBattleMissionSpawnHandler), "_missionAgentSpawnLogic").SetValue(handler, spawnLogic);

        var sizing = new CoopBattleMissionSpawnHandler.SideSizing(true, true, DefenderSideTotal, AttackerOwned,
            ServerBattleSize);
        AccessTools.Method(typeof(CoopBattleMissionSpawnHandler), "RunJointInit").Invoke(handler,
            new object[] { sizing, defender.CaptureAllocationSnapshot(), attacker.CaptureAllocationSnapshot() });

        // Mid-battle reserve refreshes recompute lifetime quotas from the settings Init stored, so they must hold
        // the shared policy too.
        Assert.Equal(CoopBattleMissionSpawnHandler.SharedMaximumReinforcementWaveCount,
            spawnLogic.SpawnSettings.MaximumReinforcementWaveCount);

        return spawnLogic._phases;
    }

    private static DefaultBattleMissionAgentSpawnLogic CreateSpawnLogic(Mission mission)
    {
        // The native constructor needs the scene timer; the joint Init only needs the fields set here.
        var spawnLogic = ObjectHelper.SkipConstructor<DefaultBattleMissionAgentSpawnLogic>();
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_phases").SetValue(spawnLogic,
            new[] { new List<MissionSpawnPhase>(), new List<MissionSpawnPhase>() });
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_numberOfTroopsInTotal").SetValue(spawnLogic, new int[2]);
        AccessTools.Field(typeof(DefaultBattleMissionAgentSpawnLogic), "_battleSideSpawnContexts").SetValue(spawnLogic,
            new[]
            {
                new MissionBattleSideSpawnContext(spawnLogic, BattleSideEnum.Defender, null, isPlayerSide: false),
                new MissionBattleSideSpawnContext(spawnLogic, BattleSideEnum.Attacker, null, isPlayerSide: true),
            });
        spawnLogic.Mission = mission;
        AccessTools.Field(typeof(Mission), "_initialAgentCountPerSide").SetValue(mission, new int[2]);

        return spawnLogic;
    }

    /// <summary>
    /// Lets the engine's option store and spawn-phase bookkeeping run headless: the option store's static
    /// initializer asks the native layer for the system language, and enabling a side's spawner would start
    /// native deployment. Patches are scoped to one test.
    /// </summary>
    private sealed class HeadlessSpawnEngine : IDisposable
    {
        private readonly Harmony harmony = new Harmony("e2e.tests.battle-shared-wave-policy");

        private static Action? duringInit;

        public HeadlessSpawnEngine()
        {
            harmony.Patch(AccessTools.Method(typeof(TaleWorlds.Engine.Utilities), "GetSystemLanguage"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(HeadlessSpawnEngine), nameof(SystemLanguage))));
            harmony.Patch(AccessTools.Method(typeof(DefaultBattleMissionAgentSpawnLogic), "CheckDeployment"),
                prefix: new HarmonyMethod(AccessTools.Method(typeof(HeadlessSpawnEngine), nameof(SkipDeployment))));
        }

        public void DuringInit(Action action)
        {
            duringInit = action;
            harmony.Patch(AccessTools.Method(typeof(DefaultBattleMissionAgentSpawnLogic),
                nameof(DefaultBattleMissionAgentSpawnLogic.InitWithSinglePhase)),
                postfix: new HarmonyMethod(typeof(HeadlessSpawnEngine), nameof(AfterNativeInit)));
        }

        private static void AfterNativeInit() => duringInit?.Invoke();

        private static bool SystemLanguage(ref string __result)
        {
            __result = "English";
            return false;
        }

        private static bool SkipDeployment(ref bool __result)
        {
            __result = false;
            return false;
        }

        public void Dispose()
        {
            duringInit = null;
            harmony.UnpatchAll(harmony.Id);
        }
    }
}