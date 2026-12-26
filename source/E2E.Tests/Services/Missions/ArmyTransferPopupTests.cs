using Common.Util;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Battles;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.Order;
using Xunit.Abstractions;

namespace E2E.Tests.Services.Missions;

/// <summary>Checks the native transfer popup of an army player who falls.</summary>
public class ArmyTransferPopupTests : MissionTestEnvironment
{
    public ArmyTransferPopupTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void OpenTransferClosesAndTroopPlacementStaysOffWhenThePlayerFalls()
    {
        using var fixture = new MissionEngineFixture();
        var (battleId, partyIds) = SetupCoopBattle("A", "enemy");
        var army = new BattleArmy("A", new[] { "A" }, AttackerPartyIds(partyIds[0]));
        var client = Clients.First();
        client.Call(() =>
        {
            var (mission, battle) = EnterArmyBattle(fixture, client, battleId, new[] { army }, new BattleHostAssignment("A", new[] { "enemy" }, 1));
            mission.Shell.MissionBehaviors.Add(battle);
            var menu = ObjectHelper.SkipConstructor<MissionOrderVM>();
            var transfer = ObjectHelper.SkipConstructor<MissionOrderTroopControllerVM>();
            AccessTools.Field(typeof(MissionOrderVM), "_orderSets").SetValue(menu, new MBBindingList<OrderSetVM>());
            AccessTools.Field(typeof(MissionOrderVM), "_troopController").SetValue(menu, transfer);
            bool placementSuspended = false;
            AccessTools.Field(typeof(MissionOrderVM), "_callbacks").SetValue(menu,
                new MissionOrderCallbacks { SetSuspendTroopPlacer = suspended => placementSuspended = suspended });
            AccessTools.Field(typeof(MissionOrderTroopControllerVM), "MissionOrder").SetValue(transfer, menu);
            AccessTools.Field(typeof(MissionOrderTroopControllerVM), "_isTransferActive").SetValue(transfer, true);

            // The native event handler can't see a headless mission, so run what the patch adds to it.
            AccessTools.Method(typeof(ArmyDeploymentPatches), "CloseTransferAfterFalling").Invoke(null, new object[] { menu });

            Assert.False(transfer.IsTransferActive);
            Assert.True(placementSuspended);
        });
    }
}
