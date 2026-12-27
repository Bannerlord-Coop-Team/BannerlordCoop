using Common.Network;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Players;
using Missions.Messages;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>#5392: "Capture the enemy." against a teammate who got into the mission while another one simulated the battle.</summary>
public class CaptureEnemyLateEntryTests : MapEventTestBase
{
    public CaptureEnemyLateEntryTests(ITestOutputHelper output) : base(output, numClients: 3) { }

    /// <summary>The simulation keeps the claim when the teammate gets in. When its player leaves, the mission takes it over.</summary>
    [Fact]
    public void Click_AfterACancelledSimulation_IsDeniedWhileATeammateIsInTheMission()
    {
        var context = CreateServerMapEvent();
        var latePartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var simulatingPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var clients = Clients.ToArray();
        var (clicker, late, simulating) = (clients[0], clients[1], clients[2]);
        Register(clicker, "clicker", context.AttackerPartyId);
        Register(late, "late", latePartyId);
        Register(simulating, "simulating", simulatingPartyId);

        Server.Call(() => StartAcceptedSimulation(simulating, context, simulatingPartyId), MapEventDisabledMethods);
        Server.SimulateMessage(late.NetPeer, new NetworkMissionEntered("late", context.MapEventId, 0));
        simulating.Call(() => simulating.Resolve<INetwork>().SendAll(new NetworkCancelBattleSimulation(context.MapEventId)),
            MapEventDisabledMethods);
        WoundWholeParty(context.DefenderPartyId, 5);
        Assert.True(ServerBattleModeArbiter.IsMissionClaimed(context.MapEventId));
        Server.NetworkSentMessages.Clear();

        clicker.Call(() => clicker.Resolve<INetwork>().SendAll(new NetworkRequestCaptureEnemy(context.MapEventId)),
            BattleResultDisabledMethods);

        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.Equal(BattleConclusionDeniedReason.BattleUnderway, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));

        void Register(EnvironmentInstance client, string controllerId, string partyId)
        {
            RegisterAsPlayerParty(controllerId, TestEnvironment.CreateRegisteredObject<Hero>(), partyId);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
        }
    }
}
