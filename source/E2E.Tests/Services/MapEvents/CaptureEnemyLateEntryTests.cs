using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Missions;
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

    /// <summary>
    /// The simulation keeps the claim when the teammate gets in and releases it when its player leaves, so only the mission's
    /// membership still shows that somebody is in there.
    /// </summary>
    [Fact]
    public void Click_AfterACancelledSimulation_IsDeniedWhileATeammateIsInTheMission()
    {
        var context = CreateServerMapEvent();
        var latePartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var simulatingPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var clients = Clients.ToArray();
        var partyIds = new[] { context.AttackerPartyId, latePartyId, simulatingPartyId };
        var controllerIds = new[] { "clicker", "late", "simulating" };
        for (int i = 0; i < clients.Length; i++)
        {
            RegisterAsPlayerParty(controllerIds[i], TestEnvironment.CreateRegisteredObject<Hero>(), partyIds[i]);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerIds[i], clients[i].NetPeer);
        }

        Server.Call(() => StartAcceptedSimulation(clients[2], context, simulatingPartyId), MapEventDisabledMethods);
        Server.SimulateMessage(clients[1].NetPeer, new NetworkMissionEntered("late", context.MapEventId, 0));
        clients[2].Call(() => clients[2].Resolve<INetwork>().SendAll(new NetworkCancelBattleSimulation(context.MapEventId)),
            MapEventDisabledMethods);
        WoundWholeParty(context.DefenderPartyId, 5);
        Server.Call(() =>
        {
            Assert.False(ServerBattleModeArbiter.IsClaimed(context.MapEventId));
            Assert.True(Server.Resolve<IMissionMembershipRegistry>().IsInstanceOccupied(context.MapEventId));
        });
        Server.NetworkSentMessages.Clear();

        clients[0].Call(() => clients[0].Resolve<INetwork>().SendAll(new NetworkRequestCaptureEnemy(context.MapEventId)),
            BattleResultDisabledMethods);

        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.Equal(CaptureEnemyDeniedReason.BattleUnderway, denied.Reason);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEndBattleMission>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>());
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));
    }
}
