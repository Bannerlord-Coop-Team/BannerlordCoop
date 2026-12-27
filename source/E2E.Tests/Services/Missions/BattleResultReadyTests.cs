using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Network.Messages;
using Common.Util;
using Coop.Core.Server.Services.Instances;
using Coop.Core.Server.Services.Instances.Handlers;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.PlayerCaptivityService.Messages;
using GameInterface.Services.Players;
using HarmonyLib;
using Missions;
using Missions.Battles;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Tests BR-005 result-ready finalization before another player can join an ended battle.</summary>
public class BattleResultReadyTests : MissionTestEnvironment
{
    private const string PendingJoiner = "pending-joiner";
    private const int TroopsPerParty = 5;

    public BattleResultReadyTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void CoopMissionVictory_DoesNotSendLegacyImmediateConclusion()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "campaign-player");
        var host = Clients.First();

        host.Call(() =>
        {
            Assert.True(host.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            host.NetworkSentMessages.Clear();
            bool wasInCoopBattleMission = BattleConclusionGate.IsInCoopBattleMission;
            BattleConclusionGate.IsInCoopBattleMission = true;
            try
            {
                mapEvent.BattleState = BattleState.DefenderVictory;
            }
            finally
            {
                BattleConclusionGate.IsInCoopBattleMission = wasInCoopBattleMission;
            }
        }, VictoryConclusionDisabledMethods());

        Assert.Empty(host.NetworkSentMessages.GetMessages<NetworkChangeBattleState>());
        AssertMapEventPresent(mapEventId);
    }

    // A coop mission victory sets the client's BattleState without the managed-write error or a relayed state change.
    [Theory]
    [InlineData(BattleSideEnum.Attacker, BattleState.AttackerVictory)]
    [InlineData(BattleSideEnum.Defender, BattleState.DefenderVictory)]
    public void CoopMissionOverrideWinner_WindsDownLocallyWithoutAManagedClientWrite(BattleSideEnum winner, BattleState expected)
    {
        var (mapEventId, _) = SetupCoopBattle("host", "campaign-player");
        var host = Clients.First();
        var diagnostics = new List<string>();
        Action<string> capture = message =>
        {
            if (message.Contains("Client updated managed") && message.Contains("BattleState"))
                diagnostics.Add(message);
        };
        OutputSinkManager.AddLogCallback(capture);
        try
        {
            host.Call(() =>
            {
                Assert.True(host.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
                host.NetworkSentMessages.Clear();
                bool wasInCoopBattleMission = BattleConclusionGate.IsInCoopBattleMission;
                BattleConclusionGate.IsInCoopBattleMission = true;
                try
                {
                    mapEvent.SetOverrideWinner(winner);
                }
                finally
                {
                    BattleConclusionGate.IsInCoopBattleMission = wasInCoopBattleMission;
                }

                Assert.Equal(expected, mapEvent.BattleState);
            }, VictoryConclusionDisabledMethods());
        }
        finally
        {
            OutputSinkManager.RemoveLogCallback(capture);
        }

        Assert.Empty(diagnostics);
        Assert.Empty(host.NetworkSentMessages.GetMessages<NetworkChangeBattleState>());
        AssertMapEventPresent(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void SoleMissionMemberReportsDefeat_FinalizesBeforeMissionLeave()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "campaign-player");
        var host = Clients.First();
        RegisterPeer(host, "host");
        EnterBattleWithMembership(host, "host", mapEventId);

        var concluded = 0;
        Server.Resolve<IMessageBroker>().Subscribe<MapEventConcluded>(_ => concluded++);

        SendResult(host, mapEventId, BattleState.DefenderVictory);

        Assert.Equal(1, concluded);
        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_WaitsForOtherMissionMemberThenFinalizes()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "successor");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "successor");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        EnterBattleWithMembership(clients[1], "successor", mapEventId);

        SendResult(clients[0], mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        SendResult(clients[1], mapEventId, BattleState.AttackerVictory);
        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_DoesNotFinalizeWhileAnotherMemberIsLoading()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "loading-player");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "loading-player");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        EnterBattleWithMembership(clients[1], "loading-player", mapEventId, missionReady: false);

        SendResult(clients[0], mapEventId, BattleState.AttackerVictory);

        AssertMapEventPresent(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_WaitsForAcceptedJoinerResult()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "battle-opponent");
        var joinerPartyId = CreateRegisteredObject<MobileParty>();
        var joinerHeroId = CreateRegisteredObject<Hero>();
        string? joinerPartyBaseId = null;
        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerPartyId, out var joinerParty));
            Assert.True(Server.ObjectManager.TryGetId(joinerParty.Party, out joinerPartyBaseId));
        });
        RegisterAsPlayerParty("joining-player", joinerHeroId, joinerPartyId);

        var clients = Clients.ToArray();
        SetControllerId(clients[1], "joining-player");
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "joining-player");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        bool? reservationPrecededJoinCommit = null;
        Server.Resolve<IMessageBroker>().Subscribe<BattleJoinAccepted>(payload =>
        {
            if (payload.What.ControllerId != "joining-player" || reservationPrecededJoinCommit != null)
                return;

            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(joinerPartyBaseId!, out var joinerParty));
            reservationPrecededJoinCommit = joinerParty.MapEventSide == null;
        });

        clients[1].Call(() => clients[1].Resolve<INetwork>().SendAll(
            new NetworkRequestJoinBattle(
                Guid.NewGuid().ToString(),
                mapEventId,
                joinerPartyBaseId!,
                BattleSideEnum.Attacker)));

        Assert.True(reservationPrecededJoinCommit);
        SendResult(clients[0], mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        EnterBattle(clients[1], mapEventId);
        Server.Call(
            () => Server.SimulateMessage(
                clients[1].NetPeer,
                new NetworkMissionEntered("joining-player", mapEventId, 0)),
            VictoryConclusionDisabledMethods());

        AssertMapEventPresent(mapEventId);
        SendResult(clients[1], mapEventId, BattleState.AttackerVictory);
        AssertMapEventRemoved(mapEventId);
    }

    // The resolved host leaving with an accepted join outstanding holds the emptied battle for that joiner.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void ResolvedHostLeavesBeforeAcceptedJoinerEnters_HoldsBattle()
    {
        HoldEmptiedBattleForJoiner();
    }

    // Cancelling the held join releases the emptied battle, which concludes from the host's retained report.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_FinalizesWhenAcceptedJoinIsCancelled()
    {
        var (mapEventId, _, reservationId) = HoldEmptiedBattleForJoiner();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinCancelled(mapEventId, PendingJoiner, reservationId)), VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    // The pending joiner whose game opens no mission releases the emptied battle.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_FinalizesWhenAcceptedJoinerRefusesToOpen()
    {
        var (mapEventId, joiner, reservationId) = HoldEmptiedBattleForJoiner();

        joiner.Call(() => joiner.Resolve<INetwork>().SendAll(new NetworkBattleOpenRefused(mapEventId, reservationId)),
            VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    // The held join expiring on a campaign tick releases the emptied battle.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_FinalizesWhenAcceptedJoinExpires()
    {
        var (mapEventId, _, _) = HoldEmptiedBattleForJoiner(TimeSpan.Zero);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()),
            VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    // A player who only joined at the menu doesn't keep the mission's claim, so a simulation can start while that join
    // still holds the old result. The result must not end the battle under the simulation.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_WhoseJoinExpiresDuringASimulation_FinalizesOnceTheSimulationIsCancelled()
    {
        var (mapEventId, _, _) = HoldEmptiedBattleForJoiner(TimeSpan.Zero, entersMission: false);
        Server.Call(() =>
        {
            Server.Resolve<ServerBattleCompletionHandler>().ConclusionRetryDelay = TimeSpan.Zero;
            Assert.True(ServerBattleModeArbiter.TryClaimSimulation(mapEventId));
        });

        // The first tick ends the join, the second one is the retry.
        TickCampaign();
        AssertMapEventPresent(mapEventId);
        TickCampaign();
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Assert.True(ServerBattleModeArbiter.ReleaseSimulation(mapEventId)));
        TickCampaign();
        AssertMapEventRemoved(mapEventId);

        void TickCampaign() => Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()),
            VictoryConclusionDisabledMethods());
    }

    // The pending joiner disconnecting after the last member left releases the emptied battle.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_FinalizesWhenAcceptedJoinerDisconnects()
    {
        var (mapEventId, joiner, _) = HoldEmptiedBattleForJoiner();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new PlayerDisconnected(joiner.NetPeer, default)), VictoryConclusionDisabledMethods());
        // Other disconnect subscribers queue their own game-thread follow-up work.
        Server.PumpGameThread();

        AssertMapEventRemoved(mapEventId);
    }

    // A joiner entering the held battle keeps it open until that joiner reports its own result.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_JoinerEntryWaitsForItsOwnResult()
    {
        var (mapEventId, joiner, _) = HoldEmptiedBattleForJoiner();

        EnterBattleWithMembership(joiner, PendingJoiner, mapEventId);
        AssertMapEventPresent(mapEventId);

        SendResult(joiner, mapEventId, BattleState.AttackerVictory);
        AssertMapEventRemoved(mapEventId);
    }

    // The winner is gone and the player who gets in late finds nobody left to fight, so the server ends the battle as the
    // win. A late player of the beaten side ends it too.
    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    [Trait("Requirement", "BR-005")]
    public void WinnerLeftBeforeTheLastPlayerGotIn_TheLastPlayerEndsTheBattleAsTheWin(BattleSideEnum winner)
    {
        var (mapEventId, _, latePlayer) = WinAndLeaveWhileAnotherPlayerLoads(winner);
        EnterMissionLate(latePlayer, mapEventId);

        AssertReadyPlayerEndsTheBattleAsTheWin(latePlayer, mapEventId, winner);
    }

    // The server could not write the win. The teammate has nobody to fight, so the battle ends without a winner.
    [Fact]
    [Trait("Requirement", "BR-005")]
    public void WinTheServerCannotWrite_StillEndsTheBattle()
    {
        var (mapEventId, _, teammate) = WinAndLeaveWhileAnotherPlayerLoads();
        EnterMissionLate(teammate, mapEventId);

        teammate.Call(() => teammate.Resolve<IMessageBroker>().Publish(this, new BattleMissionReady(mapEventId)),
            VictoryConclusionDisabledMethods()
                .Append(AccessTools.PropertySetter(typeof(MapEvent), nameof(MapEvent.BattleState))).ToList());

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.Equal(BattleState.AttackerVictory, conclusion.BattleState);
        Assert.False(conclusion.Applied);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
        AssertMapEventRemoved(mapEventId);
    }

    // A winner back at the menu can't capture the wounded enemies while a teammate still loads into the mission, or is in it but
    // not ready yet. The refused click costs nothing, because the battle ends as the win once the teammate is ready.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Requirement", "BR-005")]
    public void HeldEmptyBattle_RefusesACaptureUntilTheTeammateIsReady(bool teammateGotIn)
    {
        var (mapEventId, host, teammate) = WinAndLeaveWhileAnotherPlayerLoads();
        if (teammateGotIn)
            EnterMissionLate(teammate, mapEventId);
        Server.NetworkSentMessages.Clear();

        host.Call(() => host.Resolve<INetwork>().SendAll(new NetworkRequestCaptureEnemy(mapEventId)),
            VictoryConclusionDisabledMethods());

        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.Equal(BattleConclusionDeniedReason.BattleUnderway, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
        AssertMapEventPresent(mapEventId);

        if (!teammateGotIn)
            EnterMissionLate(teammate, mapEventId);
        AssertReadyPlayerEndsTheBattleAsTheWin(teammate, mapEventId, BattleSideEnum.Attacker);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_FinalizesWhenLoadingMemberDeparts()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "loading-player");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "loading-player");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        EnterBattleWithMembership(clients[1], "loading-player", mapEventId, missionReady: false);

        SendResult(clients[0], mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        Server.Call(
            () => Server.SimulateMessage(
                clients[1].NetPeer,
                new NetworkMissionLeft("loading-player", mapEventId)),
            VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_FinalizesWhenAcceptedJoinerIsCancelled()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "battle-opponent");
        var host = Clients.First();
        RegisterPeer(host, "host");
        EnterBattleWithMembership(host, "host", mapEventId);
        var reservationId = Guid.NewGuid();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinAccepted(mapEventId, "cancelled-joiner", reservationId, host.NetPeer, entersMission: true)));
        SendResult(host, mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinCancelled(mapEventId, "cancelled-joiner", reservationId)), VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void CancellingDuplicateJoinKeepsExistingReservation()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "battle-opponent");
        var host = Clients.First();
        RegisterPeer(host, "host");
        EnterBattleWithMembership(host, "host", mapEventId);
        var firstReservationId = Guid.NewGuid();
        var secondReservationId = Guid.NewGuid();

        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this,
                new BattleJoinAccepted(mapEventId, "joining-player", firstReservationId, host.NetPeer, entersMission: true));
            broker.Publish(this,
                new BattleJoinAccepted(mapEventId, "joining-player", secondReservationId, host.NetPeer, entersMission: true));
        });
        SendResult(host, mapEventId, BattleState.AttackerVictory);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinCancelled(mapEventId, "joining-player", secondReservationId)), VictoryConclusionDisabledMethods());
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinCancelled(mapEventId, "joining-player", firstReservationId)), VictoryConclusionDisabledMethods());
        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void DisconnectRemovesOnlyThatPeersReservation()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "battle-opponent");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        var retainedReservationId = Guid.NewGuid();

        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this,
                new BattleJoinAccepted(mapEventId, "joining-player", retainedReservationId, clients[0].NetPeer, entersMission: true));
            broker.Publish(this,
                new BattleJoinAccepted(mapEventId, "joining-player", Guid.NewGuid(), clients[1].NetPeer, entersMission: true));
            broker.Publish(this, new PlayerDisconnected(clients[1].NetPeer, default));
        });
        SendResult(clients[0], mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            this,
            new BattleJoinCancelled(mapEventId, "joining-player", retainedReservationId)),
            VictoryConclusionDisabledMethods());
        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void HostResult_FinalizesWhenAcceptedJoinerReservationExpires()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "battle-opponent");
        var host = Clients.First();
        RegisterPeer(host, "host");
        EnterBattleWithMembership(host, "host", mapEventId);

        Server.Call(() =>
        {
            Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = TimeSpan.Zero;
            Server.Resolve<IMessageBroker>().Publish(
                this,
                new BattleJoinAccepted(mapEventId, "stalled-joiner", Guid.NewGuid(), host.NetPeer, entersMission: true));
        });
        SendResult(host, mapEventId, BattleState.AttackerVictory);
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()),
            VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void ResolvedMembersLeaveBeforePromotionReplay_FinalizesFromAgreedReports()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "successor");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "successor");
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        EnterBattleWithMembership(clients[1], "successor", mapEventId);

        Server.Call(() =>
        {
            Server.SimulateMessage(
                clients[0].NetPeer,
                new NetworkBattleResultReady(mapEventId, BattleState.DefenderVictory, hostEpoch: 1));
            Server.SimulateMessage(
                clients[0].NetPeer,
                new NetworkMissionLeft("host", mapEventId));
            Server.SimulateMessage(
                clients[1].NetPeer,
                new NetworkBattleResultReady(mapEventId, BattleState.DefenderVictory, hostEpoch: 2));
            Server.SimulateMessage(
                clients[1].NetPeer,
                new NetworkMissionLeft("successor", mapEventId));
        }, VictoryConclusionDisabledMethods());

        AssertMapEventRemoved(mapEventId);
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void SuccessorReceivesResolvedStateAfterBecomingHost()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "successor");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        RegisterPeer(clients[1], "successor");
        var successorController = clients[1].Resolve<CoopBattleController>();
        EnterBattleWithMembership(clients[0], "host", mapEventId);
        EnterBattleWithMembership(clients[1], "successor", mapEventId);

        SendResult(clients[0], mapEventId, BattleState.DefenderVictory);
        AssertMapEventPresent(mapEventId);

        Server.Call(
            () => Server.SimulateMessage(
                clients[0].NetPeer,
                new NetworkMissionLeft("host", mapEventId)),
            VictoryConclusionDisabledMethods());

        AssertMapEventPresent(mapEventId);
        clients[1].Call(() =>
        {
            Assert.True(successorController.ResultCommitter.TryGetResolvedState(out var state));
            Assert.Equal(BattleState.DefenderVictory, state);
            successorController.ResultCommitter.ReportAcceptedResult();
        }, VictoryConclusionDisabledMethods());
        AssertMapEventRemoved(mapEventId);
    }

    [Theory]
    [InlineData(true, Mission.MissionTeamAITypeEnum.FieldBattle)]
    [InlineData(false, Mission.MissionTeamAITypeEnum.FieldBattle)]
    // The field rows cover both leave orders. One siege row guards the proximity check beyond field battles after victory and adoption.
    [InlineData(true, Mission.MissionTeamAITypeEnum.Siege)]
    public void EnemyRout_PeerCanLeaveWithVictoryNearRoutedEnemy(bool hostLeavesFirst, Mission.MissionTeamAITypeEnum missionType)
    {
        using var fixture = new MissionEngineFixture();
        var (mapEventId, _) = SetupCoopBattle("host", "unconnected-defender", "successor");
        var host = Clients.First();
        var successor = Clients.Last();
        SetControllerId(successor, "successor");
        RegisterPeer(host, "host");
        RegisterPeer(successor, "successor");

        var (hostMission, hostController, hostEndLogic) = CreateBattleMission(host);
        var (successorMission, successorController, successorEndLogic) = CreateBattleMission(successor);
        var victoryDisabledMethods = VictoryConclusionDisabledMethods();

        EnterBattleWithMembership(host, "host", mapEventId);
        host.Call(hostController.OnDeploymentFinished);
        EnterBattleWithMembership(successor, "successor", mapEventId);

        var agentId = SpawnRoutedEnemy();
        host.Call(ResolveHostRoutVictory, victoryDisabledMethods);

        fixture.UseProximityAgentApi();
        BattleSpawnGate.BeginBattle(mapEventId);
        try
        {
            if (hostLeavesFirst)
            {
                // Deliver the host's real leave message without clearing the surviving client's shared test-process gate.
                Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId));
                AssertHost(Server, mapEventId, "successor");
            }

            AssertMapEventPresent(mapEventId);
            successor.Call(() =>
            {
                ApplySuccessorVictory();
                var registry = successor.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryGetAgentInfo(agentId, out var info));
                Assert.Equal(hostLeavesFirst ? "successor" : "host", info.CurrentAuthority);
                PrepareRoutedEnemyForProximity(info.Agent);

                Assert.False(successorMission.EndMissionCalled);
                Assert.Equal(BattleEndLogic.ExitResult.True, successorEndLogic.TryExit());
                Assert.True(successorMission.EndMissionCalled);
            }, victoryDisabledMethods);
        }
        finally
        {
            BattleSpawnGate.EndBattle();
        }

        successor.Call(successorController.OnEndMissionInternal, victoryDisabledMethods);
        if (!hostLeavesFirst)
            host.Call(hostController.OnEndMissionInternal, victoryDisabledMethods);
        AssertMapEventRemoved(mapEventId);

        (MockMission Mission, CoopBattleController Controller, BattleEndLogic EndLogic) CreateBattleMission(EnvironmentInstance client)
        {
            var controller = client.Resolve<CoopBattleController>();
            MockMission mission = null!;
            BattleEndLogic endLogic = null!;
            client.Call(() =>
            {
                mission = fixture.CreateMission(client);
                mission.PlayerTeam = mission.AttackerTeam;
                mission.Shell.MissionTeamAIType = missionType;
                endLogic = AttachBattleEndLogic(mission, controller);
                SpawnMainAgent(mission);
            });
            return (mission, controller, endLogic);
        }

        Guid SpawnRoutedEnemy()
        {
            var id = Guid.NewGuid();
            successor.Call(() =>
            {
                var enemy = successorMission.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                    .Controller(AgentControllerType.None).Team(successorMission.DefenderTeam.Shell));
                var registry = successor.Resolve<INetworkAgentRegistry>();
                Assert.True(registry.TryRegisterAgent("host", id, enemy));
                successor.Resolve<IMessageBroker>().Publish(this, new NetworkBattleAgentRetreatState(id, true, 0));
                Assert.True(enemy.IsRunningAway);
            });
            return id;
        }

        void ResolveHostRoutVictory()
        {
            // Stand in for vanilla's timed retreat check so BattleEndLogic produces the host's rout result.
            hostEndLogic._isEnemySideRetreating = true;
            MissionResult result = null;
            Assert.True(hostEndLogic.MissionEnded(ref result));
            Assert.True(result.EnemyRetreated);
            hostMission.Shell.MissionResult = result;
            hostController.ResultCommitter.ReportResolvedResult(result);
        }

        void ApplySuccessorVictory()
        {
            successorController.OnDeploymentFinished();
            MissionResult result = null;
            Assert.True(successorEndLogic.MissionEnded(ref result));
            Assert.Equal(BattleState.AttackerVictory, result.BattleState);
            Assert.True(result.PlayerVictory);

            successorMission.Shell.MissionResult = result;
            // Stand in for the native mission tick applying the result so TryExit can check proximity after victory.
            successorMission.Shell._missionEnded = true;
        }

        void PrepareRoutedEnemyForProximity(Agent enemy)
        {
            Assert.True(enemy.IsActive());
            Assert.True(AgentMirror.TryGet(enemy, out var mirror));
            NativeAgentFields.BackForProximityCheck(enemy, mirror);
            successorMission.NearbyAgent = enemy;
        }

        static void SpawnMainAgent(MockMission mock)
        {
            var player = mock.SpawnAgent(new AgentBuildData(Game.Current.PlayerTroop)
                .Controller(AgentControllerType.Player).Team(mock.PlayerTeam.Shell));
            Assert.True(AgentMirror.TryGet(player, out var mirror));
            NativeAgentFields.BackForProximityCheck(player, mirror);
            mock.Shell._mainAgent = mock.MainAgent = player;
        }
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void DirectJoinRequest_ConcludedMapEvent_DoesNotAddParty()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "other-player");
        var joinerHeroId = CreateRegisteredObject<Hero>();
        var joinerId = CreateRegisteredObject<MobileParty>();
        RegisterAsPlayerParty("joining-player", joinerHeroId, joinerId);
        string? joinerPartyId = null;

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(joinerId, out var joiner));
            Assert.True(Server.ObjectManager.TryGetId(joiner.Party, out joinerPartyId));
            mapEvent._battleState = BattleState.AttackerVictory;
        });

        var client = Clients.First();
        RegisterPeer(client, "joining-player");
        client.Call(() => client.Resolve<INetwork>().SendAll(
            new NetworkRequestJoinBattle(
                Guid.NewGuid().ToString(),
                mapEventId,
                joinerPartyId!,
                BattleSideEnum.Attacker)));

        Server.Call(() =>
        {
            Assert.True(Server.ObjectManager.TryGetObject<PartyBase>(joinerPartyId, out var joinerParty));
            Assert.Null(joinerParty.MapEventSide);
        });
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void RejectedBattleStateApplyRollsBackConclusionFence()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "late-player");
        var clients = Clients.ToArray();
        RegisterPeer(clients[0], "host");
        EnterBattleWithMembership(clients[0], "host", mapEventId);

        Server.Call(() =>
        {
            var missionManager = Server.Resolve<IMissionManager>();
            Assert.True(missionManager.TryBeginActiveInstanceConclusion(mapEventId, new[] { "host" }));
            Assert.True(Server.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));

            Server.Resolve<IMessageBroker>().Publish(
                this,
                new NetworkChangeBattleState(
                    mapEventId,
                    BattleState.AttackerVictory,
                    assignment.Epoch - 1));

            Assert.True(missionManager.TryEnterMission(
                clients[1].NetPeer,
                "late-player",
                mapEventId,
                out _));
            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.Equal(BattleState.None, mapEvent.BattleState);
        }, VictoryConclusionDisabledMethods());
    }

    [Fact]
    [Trait("Requirement", "BR-005")]
    public void MissingMapEvent_DoesNotRetryRejectedConclusion()
    {
        var (mapEventId, _) = SetupCoopBattle("host", "campaign-player");
        var host = Clients.First();
        RegisterPeer(host, "host");
        EnterBattleWithMembership(host, "host", mapEventId);

        var publishedConclusions = 0;
        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Subscribe<AuthoritativeBattleConclusionRequested>(_ => publishedConclusions++);
            Server.Resolve<ServerBattleCompletionHandler>().ConclusionRetryDelay = TimeSpan.Zero;

            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.Remove(mapEvent));
        });

        SendResult(host, mapEventId, BattleState.AttackerVictory);
        Assert.Equal(1, publishedConclusions);

        Server.Call(() =>
        {
            var broker = Server.Resolve<IMessageBroker>();
            broker.Publish(this, new CampaignTick());
            broker.Publish(this, new CampaignTick());
        }, VictoryConclusionDisabledMethods());
        Assert.Equal(1, publishedConclusions);
    }

    // Reports the host's result, accepts a join for the second client and has the host leave, then checks the
    // emptied battle is still held for that join.
    private (string MapEventId, EnvironmentInstance Joiner, Guid ReservationId) HoldEmptiedBattleForJoiner(
        TimeSpan? reservationTimeout = null,
        bool entersMission = true)
    {
        var (mapEventId, _) = SetupCoopBattle("host", PendingJoiner);
        var clients = Clients.ToArray();
        var host = clients[0];
        var joiner = clients[1];
        RegisterPeer(host, "host");
        RegisterPeer(joiner, PendingJoiner);
        EnterBattleWithMembership(host, "host", mapEventId);
        var reservationId = Guid.NewGuid();

        Server.Call(() =>
        {
            if (reservationTimeout.HasValue)
                Server.Resolve<ServerBattleJoinHandler>().JoinReservationTimeout = reservationTimeout.Value;
            Server.Resolve<IMessageBroker>().Publish(
                this,
                new BattleJoinAccepted(mapEventId, PendingJoiner, reservationId, joiner.NetPeer, entersMission));
        });
        ReportWinAndLeave(host, mapEventId, BattleState.AttackerVictory);
        return (mapEventId, joiner, reservationId);
    }

    // The host leaves an empty mission, but the server keeps the battle for the player who is still on the way in.
    private void ReportWinAndLeave(EnvironmentInstance host, string mapEventId, BattleState state)
    {
        SendResult(host, mapEventId, state);
        AssertMapEventPresent(mapEventId);

        Server.Call(() => Server.SimulateMessage(host.NetPeer, new NetworkMissionLeft("host", mapEventId)),
            VictoryConclusionDisabledMethods());

        Server.Call(() => Assert.False(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out _)));
        AssertMapEventPresent(mapEventId);
    }

    // The server sends both players into the mission. Only the host gets in, beats the other side, wins and leaves.
    // Attackers win by wounding every defender, and their teammate still loads. Defenders win by killing the last attacker,
    // whose other men were wounded before the battle, and that attacker still loads.
    private (string MapEventId, EnvironmentInstance Host, EnvironmentInstance LatePlayer) WinAndLeaveWhileAnotherPlayerLoads(
        BattleSideEnum winner = BattleSideEnum.Attacker)
    {
        var starter = Clients.First();
        var otherPlayer = Clients.ElementAt(1);
        string mapEventId;
        string[] partyIds;
        EnvironmentInstance host, latePlayer;
        BattleSideEnum beatenSide;
        string beatenPartyId;
        int beatenWoundedBefore;
        bool isKilled;
        if (winner == BattleSideEnum.Attacker)
        {
            (mapEventId, partyIds) = SetupCoopBattle("host", "enemy", PendingJoiner);
            (host, latePlayer) = (starter, otherPlayer);
            (beatenSide, beatenPartyId) = (BattleSideEnum.Defender, partyIds[1]);
            (beatenWoundedBefore, isKilled) = (0, false);
        }
        else
        {
            (mapEventId, partyIds) = SetupCoopBattle(PendingJoiner, "host");
            (host, latePlayer) = (otherPlayer, starter);
            (beatenSide, beatenPartyId) = (BattleSideEnum.Attacker, partyIds[0]);
            (beatenWoundedBefore, isKilled) = (TroopsPerParty - 1, true);
        }

        SetControllerId(latePlayer, PendingJoiner);
        RegisterPeer(host, "host");
        RegisterPeer(latePlayer, PendingJoiner);
        var troopId = CreateRegisteredObject<CharacterObject>();
        foreach (var partyId in partyIds)
            SetServerTroops(partyId, troopId, wounded: partyId == beatenPartyId ? beatenWoundedBefore : 0);

        starter.Call(() => starter.Resolve<INetwork>().SendAll(new NetworkBattleStartRequest(
            Guid.NewGuid().ToString(), (int)BattleStartMode.Mission, mapEventId, partyIds[0])), MapEventDisabledMethods);
        Assert.Equal(2, Server.NetworkSentMessages.GetMessages<NetworkStartAttackMission>().Count());
        EnterBattleWithMembership(host, "host", mapEventId);
        BeatSide(mapEventId, beatenSide, troopId, menLeft: TroopsPerParty - beatenWoundedBefore, isKilled);
        ReportWinAndLeave(host, mapEventId, winner.ToVictoryState());
        return (mapEventId, host, latePlayer);
    }

    // Kills or wounds everyone the side has left to fight.
    private void BeatSide(string mapEventId, BattleSideEnum side, string troopId, int menLeft, bool isKilled)
    {
        Server.Call(() =>
        {
            var beaten = Server.GetRegisteredObject<MapEvent>(mapEventId).GetMapEventSide(side).Parties.Single();
            Assert.True(Server.ObjectManager.TryGetId(beaten, out var beatenId));
            Assert.Equal(menLeft, beaten.Party.NumberOfHealthyMembers);

            for (int i = 0; i < menLeft; i++)
                Server.Resolve<IMessageBroker>().Publish(this,
                    new NetworkRequestBattleCasualty(beatenId, troopId, wounded: !isKilled));

            Assert.Equal(0, beaten.Party.NumberOfHealthyMembers);
            Assert.Equal(isKilled ? menLeft : 0, beaten.DiedInBattle.TotalManCount);
            Assert.Equal(isKilled ? 0 : menLeft, beaten.WoundedInBattle.TotalManCount);
        }, MapEventDisabledMethods);
    }

    // The player is in the mission, but not ready yet.
    private void EnterMissionLate(EnvironmentInstance latePlayer, string mapEventId)
    {
        EnterBattleWithMembership(latePlayer, PendingJoiner, mapEventId, missionReady: false);
        Server.Call(() =>
        {
            Assert.True(Server.Resolve<IMissionManager>().TryGetControllers(mapEventId, out var controllers));
            Assert.Equal(PendingJoiner, Assert.Single(controllers));
        });
    }

    private void AssertReadyPlayerEndsTheBattleAsTheWin(EnvironmentInstance latePlayer, string mapEventId, BattleSideEnum winner)
    {
        latePlayer.Call(() => latePlayer.Resolve<IMessageBroker>().Publish(this, new BattleMissionReady(mapEventId)),
            VictoryConclusionDisabledMethods());

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.Equal(winner.ToVictoryState(), conclusion.BattleState);
        Assert.True(conclusion.Applied);
        // The winner who left gets the result too, once like the player who got in late.
        foreach (var client in Clients)
        {
            var result = Assert.Single(client.InternalMessages.GetMessages<NetworkCommitMapEventResults>());
            Assert.Equal(winner, result.WinningSide);
        }
        Assert.Single(latePlayer.InternalMessages.GetMessages<NetworkEndBattleMission>());
        AssertMapEventRemoved(mapEventId);
    }

    private void SetServerTroops(string partyId, string troopId, int wounded = 0)
    {
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                PartyRosterStaging.SetTroops(
                    Server.GetRegisteredObject<MobileParty>(partyId).Party,
                    Server.GetRegisteredObject<CharacterObject>(troopId), TroopsPerParty, wounded);
            }
        }, MapEventDisabledMethods);
    }

    private void RegisterPeer(EnvironmentInstance client, string controllerId)
    {
        Server.Call(() => Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer));
    }

    private void EnterBattleWithMembership(
        EnvironmentInstance client,
        string controllerId,
        string mapEventId,
        bool missionReady = true)
    {
        EnterBattle(client, mapEventId, missionReady);
        Server.SimulateMessage(client.NetPeer, new NetworkMissionEntered(controllerId, mapEventId, 0));
    }

    private void SendResult(EnvironmentInstance client, string mapEventId, BattleState state)
    {
        client.Call(() =>
        {
            Assert.True(client.Resolve<IBattleHostRegistry>().TryGet(mapEventId, out var assignment));
            client.Resolve<INetwork>().SendAll(
                new NetworkBattleResultReady(mapEventId, state, assignment.Epoch));
        }, VictoryConclusionDisabledMethods());
    }

    private void AssertMapEventPresent(string mapEventId)
    {
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
    }

    private void AssertMapEventRemoved(string mapEventId)
    {
        Server.Call(() => Assert.False(Server.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _)));
    }
}
