using Common.Network;
using Coop.Api.Messaging;
using Coop.Core.Server.Services.Instances.Handlers;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.PlayerCaptivityService.Messages;
using HarmonyLib;
using Missions.Messages;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions.Naval;

/// <summary>
/// The naval end flow through the server: the battle host's result reaches its peers over the mesh and the server applies
/// it once every member reported, also when the host leaves before that. A host leaving a battle it resolved keeps the
/// naval assignment, while a land battle still promotes (M2 K23, R41a).
/// </summary>
public class NavalBattleEndFlowScenarioTests : NavalBattleTestEnvironment
{
    public NavalBattleEndFlowScenarioTests(ITestOutputHelper output) : base(output, numClients: 2) { }

    [Fact]
    public void HostWin_ReachesThePeers_AndTheServerConcludesOnce()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out var b, out var concluded);
        battle.CommitAll();

        ReportWin(a);

        Assert.True(b.Controller.ResultCommitter.TryGetResolvedState(out var peerState));
        Assert.Equal(BattleState.AttackerVictory, peerState);
        Assert.Equal(1, concluded());
        AssertMapEventRemoved(battle.MapEventId);

        b.Call(() => b.Controller.ResultCommitter.ReportAcceptedResult());
        Assert.Equal(1, concluded());
    }

    // R41a D: the host's reported result keeps it the naval host after it leaves, so the peer's later report concludes the
    // battle with it instead of a promotion that waits on the peer as the new host.
    [Fact]
    public void HostLeavesMidEnd_KeepsTheAssignment_AndThePeersReportConcludesOnce()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out var b, out var concluded);
        var pirate = battle.FieldAiHull(a, BattleSideEnum.Defender, new Vec3(0f, 300f, 0f));
        a.Commit();
        battle.TickAll();

        ReportWin(a);
        Assert.Equal(0, concluded());
        LeaveMission(battle, a);

        AssertHost(Server, battle.MapEventId, "A", "B");
        AssertHost(b.Instance, battle.MapEventId, "A", "B");
        Assert.Equal(0, concluded());
        // The server kept A as host, so no host change reaches B and it takes over no AI hull from A.
        Assert.Equal("A", b.Ship(pirate).CurrentAuthority);
        b.Ticks(3);
        Assert.True(b.Hull(pirate).IsCopy);
        Assert.Empty(b.Engine.Boardings);

        b.Call(() =>
        {
            b.Controller.Deployment.OnLocalDeploymentFinished();
            b.Controller.ResultCommitter.ReportAcceptedResult();
        }, VictoryConclusionDisabledMethods());
        Assert.Equal(1, concluded());
        AssertMapEventRemoved(battle.MapEventId);
    }

    // R41a D: the host resolves and leaves first while a member never reports (stuck in deployment). The host's finalize
    // waits for the server, and the member leaving empties the instance, which concludes with the host's result.
    [Fact]
    public void HostLeavesFirst_AndAMemberNeverReports_TheBattleConcludesOnceTheMemberLeaves()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out var b, out var concluded);
        a.Commit();
        battle.TickAll();

        ReportWin(a);
        LeaveMission(battle, a);
        Server.Call(() => Server.SimulateMessage(a.Instance.NetPeer, new NetworkMapEventFinalizeAttempted(battle.MapEventId)));

        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(battle.MapEventId, out var mapEvent)
            && !mapEvent.IsFinalized, "the departed host's finalize ended the battle before the server concluded it"));
        Assert.Equal(0, concluded());

        LeaveMission(battle, b);
        Assert.Equal(1, concluded());
        AssertMapEventRemoved(battle.MapEventId);
    }

    // Q7: the host resolves and leaves while a member stays in the mission without reporting. Past the kept-host deadline
    // the server concludes with the host's report instead of holding the battle open for the silent member.
    [Fact]
    public void HostLeavesFirst_AndAMemberStaysSilent_TheDeadlineConcludesWithTheHostsReport()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out _, out var concluded);
        a.Commit();
        battle.TickAll();
        Server.Call(() => Server.Resolve<ServerBattleCompletionHandler>().KeptHostReportTimeout = TimeSpan.Zero);

        ReportWin(a);
        LeaveMission(battle, a);
        Assert.Equal(0, concluded());

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new CampaignTick()),
            VictoryConclusionDisabledMethods());
        Assert.Equal(1, concluded());
        AssertMapEventRemoved(battle.MapEventId);
    }

    // R41a fix-loop C1: the kept naval host is still in the map event at its encounter. Its own Attack is refused, and another
    // member's Attack neither pulls it back into the mission nor holds the conclusion for it as a joiner.
    [Fact]
    public void KeptHost_CannotEnterAgain_AndAnotherMembersAttackLeavesItOut()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out var b, out var concluded);
        // Both get ships, so A is left out by the kept-host rule and not the ship-less one, and B's Attack is one a real client sends.
        GiveShip(PlayerPartyOf(a.Id));
        GiveShip(PlayerPartyOf(b.Id));
        a.Commit();
        battle.TickAll();
        ReportWin(a);
        LeaveMission(battle, a);
        int startsToA = a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count();

        RequestAttack(battle, a, "kept-host-attack");
        RequestAttack(battle, b, "member-attack");

        var replies = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>().ToArray();
        Assert.False(replies.Single(reply => reply.RequestId == "kept-host-attack").Accepted);
        Assert.True(replies.Single(reply => reply.RequestId == "member-attack").Accepted);
        Assert.Equal(startsToA, a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count());
        AssertHost(Server, battle.MapEventId, "A", "B");
        RefuseStartInTheMission(battle, b);
        Assert.Equal(0, concluded());

        b.Call(() =>
        {
            b.Controller.Deployment.OnLocalDeploymentFinished();
            b.Controller.ResultCommitter.ReportAcceptedResult();
        }, VictoryConclusionDisabledMethods());
        Assert.Equal(1, concluded());
        AssertMapEventRemoved(battle.MapEventId);
    }

    // R41a fix-loop round 3: a naval host that crashed before reporting relaunches and presses Attack while its old peer is
    // still a member. It was never kept after a result, so it is not refused.
    [Fact]
    public void HostRejoiningBeforeItsOldPeerTimesOut_IsNotRefused()
    {
        using var battle = StartServerBattle(atSea: true, out var a, out _, out var concluded);
        GiveShip(PlayerPartyOf(a.Id));
        a.Commit();
        battle.TickAll();
        int startsToA = a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count();

        RequestAttack(battle, a, "rejoined-host-attack");

        var reply = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()
            .Single(sent => sent.RequestId == "rejoined-host-attack");
        Assert.True(reply.Accepted);
        Assert.Equal(startsToA + 1, a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count());
        AssertHost(Server, battle.MapEventId, "A", "B");
        Assert.Equal(0, concluded());
    }

    // #4890: co-op fields only each player's own ships, so a ship-less army member still at the encounter is left out of
    // another member's Attack: it isn't sent a mission it can't open, and the battle doesn't wait for it as a joiner before concluding.
    [Fact]
    public void ShiplessMember_IsLeftOutOfAnotherMembersAttack()
    {
        using var battle = StartServerBattle(atSea: true, playerIds: new[] { "A", "B" }, lateJoiners: new[] { "B" }, out var concluded);
        var a = battle["A"];
        // B is still at the encounter with only its client and no mission peer, and keeps the harness default of no ships.
        var bClient = battle.Players["B"].Instance;
        GiveShip(PlayerPartyOf(a.Id));
        int startsToA = a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count();
        int startsToB = bClient.InternalMessages.GetMessages<NetworkStartAttackMission>().Count();

        RequestAttack(battle, a, "armed-member-attack");

        var reply = Server.NetworkSentMessages.GetMessages<NetworkBattleStartReply>()
            .Single(sent => sent.RequestId == "armed-member-attack");
        Assert.True(reply.Accepted);
        Assert.Equal(startsToA + 1, a.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Count());
        Assert.Equal(startsToB, bClient.InternalMessages.GetMessages<NetworkStartAttackMission>().Count());
        RefuseStartInTheMission(battle, a);

        ReportWin(a);
        Assert.Equal(1, concluded());
    }

    // The player presses Attack at the battle's encounter menu. The mission initializer is seeded first, so the server
    // reuses it instead of building one from the campaign.
    private void RequestAttack(NavalBattle battle, NavalPeer player, string requestId)
    {
        // The headless manager uses Default without loading the engine's BannerlordConfig.
        var spawnSettings = new[] { AccessTools.PropertyGetter(typeof(MBGameManager), nameof(MBGameManager.UnitSpawnPrioritization)) };
        var partyId = PlayerPartyOf(player.Id);
        Server.Call(() =>
        {
            SeedMissionScene(battle.MapEventId, new MissionInitializerRecord("test-naval"));
            Server.SimulateMessage(player.Instance.NetPeer, new NetworkBattleStartRequest(requestId, (int)BattleStartMode.Mission,
                battle.MapEventId, partyId));
        }, spawnSettings);
    }

    // A game that already is in a mission opens no second one and says so. The test clients have no handler that would.
    private void RefuseStartInTheMission(NavalBattle battle, NavalPeer member)
    {
        var start = member.Instance.InternalMessages.GetMessages<NetworkStartAttackMission>().Last();
        member.Call(() => member.Instance.Resolve<INetwork>().SendAll(
            new NetworkBattleOpenRefused(battle.MapEventId, start.ReservationId)), VictoryConclusionDisabledMethods());
    }

    // The member's mission ends and the server observes it leave.
    private void LeaveMission(NavalBattle battle, NavalPeer leaver)
    {
        leaver.Call(leaver.Network.Stop);
        Server.Call(() => Server.SimulateMessage(leaver.Instance.NetPeer, new NetworkMissionLeft(leaver.Id, battle.MapEventId)),
            VictoryConclusionDisabledMethods());
    }

    [Theory]
    [InlineData(true, "A", "B")]
    [InlineData(false, "B", null)]
    public void HostLeavesAfterTheConclusion_KeepsTheNavalAssignment_ButALandBattlePromotes(bool atSea, string expectedHost,
        string? expectedSuccessor)
    {
        using var battle = StartServerBattle(atSea, out var a, out _, out var concluded);
        battle.CommitAll();
        ReportWin(a);
        Assert.Equal(1, concluded());

        DepartBattle("A", battle.MapEventId);

        var successors = expectedSuccessor == null ? Array.Empty<string>() : new[] { expectedSuccessor };
        AssertHost(Server, battle.MapEventId, expectedHost, successors);
        foreach (var peer in battle.Peers)
            AssertHost(peer.Instance, battle.MapEventId, expectedHost, successors);
    }

    // coop.debug.naval.win on the host: its end logic resolves the battle and the committer reports it.
    private void ReportWin(NavalPeer host) => ResolveOnHost(host, BattleState.AttackerVictory);
}
