using Common.Network;
using Common.Util;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Missions.Messages;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// A player who won the battle gets their loot from the server. A winner back from the mission early waits for it, because
/// loot their own game makes has no prisoners and can differ from what the server gave their allies.
/// </summary>
public class WonBattleLootWaitTests : MapEventTestBase
{
    private const int ServerItems = 2;
    private const int ServerFreedTroops = 2;

    public WonBattleLootWaitTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(BattleSideEnum.Attacker, MapEvent.BattleTypes.FieldBattle)]
    [InlineData(BattleSideEnum.Defender, MapEvent.BattleTypes.Siege)]
    public void WinnerBackOnTheMapEarly_GetsTheServersLootOnce(BattleSideEnum side, MapEvent.BattleTypes battleType)
    {
        var (client, context) = SeatPlayerOn(side);
        AddMap(client);
        client.Call(() => client.GetRegisteredObject<MapEvent>(context.MapEventId).SetBattleType(battleType), MapEventDisabledMethods);
        WinMissionAndWaitForServer(client, context.MapEventId, side);

        ReceiveWinWithLoot(client, context, side);

        AssertServerLootIsShownOnce(client);
    }

    /// <summary>A win without a mission, by "Capture the enemy.", finds the player in the menu instead of at the result step.</summary>
    [Fact]
    public void WinFromTheMenu_ShowsTheLootBeforeTheEncounterCloses()
    {
        var (client, context) = SeatAttacker();
        AddMap(client);

        ReceiveWinWithLoot(client, context, BattleSideEnum.Attacker);

        AssertServerLootIsShownOnce(client);
    }

    /// <summary>The server ends a battle whose bandits surrendered only when the client's encounter finishes, so it can't wait.</summary>
    [Fact]
    public void WinWithoutAMission_DoesNotWaitForTheServer()
    {
        var (client, context) = SeatAttacker();

        Assert.Equal(PlayerEncounterState.PlayerVictory,
            ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Attacker, wonMission: false));
    }

    /// <summary>A raider goes on with the village's own result flow. A player who defended the village waits like any other winner.</summary>
    [Theory]
    [InlineData(BattleSideEnum.Attacker, PlayerEncounterState.PlayerVictory)]
    [InlineData(BattleSideEnum.Defender, PlayerEncounterState.ApplyResults)]
    public void WonRaidMission_OnlyTheDefenderWaitsForTheServer(BattleSideEnum winner, PlayerEncounterState expectedState)
    {
        var (client, context) = SeatPlayerOn(winner);
        client.Call(() =>
        {
            var raid = client.GetRegisteredObject<MapEvent>(context.MapEventId);
            using (new AllowedThread())
            {
                raid.Component = new RaidEventComponent(raid);
            }
        }, MapEventDisabledMethods);

        Assert.Equal(expectedState, ApplyOwnWin(client, context.MapEventId, winner, wonMission: true));
    }

    [Fact]
    public void Leave_WhileAWinnerWaitsForLoot_IsGreyedUntilTheMissionEnds()
    {
        var (client, context) = SeatAttacker();
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);
        // The game's own check reads the encountered party.
        client.Call(() => PlayerEncounter.Current._encounteredParty =
            client.GetRegisteredObject<MobileParty>(context.DefenderPartyId).Party, MapEventDisabledMethods);

        AssertGreyedUntilTheMissionEnds(client, context.MapEventId,
            nameof(EncounterGameMenuBehavior.game_menu_encounter_leave_on_condition));
    }

    [Fact]
    public void AbandonArmy_WhileAWinnerWaitsForLoot_IsGreyedUntilTheMissionEnds()
    {
        var (client, context) = SeatAttacker();
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);
        var armyLeaderId = CreateServerParty();
        client.Call(() =>
        {
            using (new AllowedThread())
            {
                var army = ObjectHelper.SkipConstructor<Army>();
                army.LeaderParty = client.GetRegisteredObject<MobileParty>(armyLeaderId);
                MobileParty.MainParty._army = army;
            }
        }, MapEventDisabledMethods);

        AssertGreyedUntilTheMissionEnds(client, context.MapEventId,
            nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_army_on_condition));
    }

    [Fact]
    public void ReturnToSettlement_WhileASallyOutWinnerWaitsForLoot_IsGreyedUntilTheMissionEnds()
    {
        var (client, context) = SeatAttacker();
        var settlementId = TestEnvironment.CreateRegisteredObject<Settlement>();
        client.Call(() =>
        {
            EnsureEncounterModel();
            var settlement = client.GetRegisteredObject<Settlement>(settlementId);
            using (new AllowedThread())
            {
                settlement._name = new TextObject("Danustica");
                client.GetRegisteredObject<MapEvent>(context.MapEventId).SetBattleType(MapEvent.BattleTypes.SallyOut);
                MobileParty.MainParty._currentSettlement = settlement;
                MobileParty.MainParty.LastVisitedSettlement = settlement;
            }
        }, MapEventDisabledMethods);
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);

        AssertGreyedUntilTheMissionEnds(client, context.MapEventId,
            nameof(EncounterGameMenuBehavior.game_menu_sally_out_go_back_to_settlement_on_condition));
    }

    /// <summary>
    /// A cancelled simulation has no result. The old win must not stand in for it, or this player's game would end a battle
    /// that the server still has open. A side leader who cancels their own simulation stays in the battle only because a
    /// teammate got into its mission meanwhile.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledSimulation_LeavesAWaitingWinnerInTheBattle(bool watchesTeammate)
    {
        var context = CreateServerMapEvent();
        // Joins before the player is seated. Later the server keeps AI parties out of the player's battle.
        var teammatePartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        AddMap(client);
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);
        if (!watchesTeammate)
            StartOnServerWhileTeammateEnters(client, context, teammatePartyId);
        var disabledMethods = MapEventDisabledMethods
            // The client's local troop setup reads the engine config the harness lacks; the server owns the simulation.
            .Append(AccessTools.Method(typeof(BattleSimulation), nameof(BattleSimulation.ResetSimulation)))
            .Append(AccessTools.Method(typeof(PlayerEncounter), nameof(PlayerEncounter.SetEncounterMenuTexts)))
            .ToList();
        client.Call(() => StartSimulation(client, context.MapEventId, watchesTeammate), disabledMethods);

        CancelSimulation(client, context.MapEventId, watchesTeammate, disabledMethods);

        client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            Assert.NotNull(encounter);
            Assert.Null(encounter.BattleSimulation);
            // The game's own check for Leave reads the encountered party.
            encounter._encounteredParty = client.GetRegisteredObject<MobileParty>(context.DefenderPartyId).Party;
            PlayerEncounter.Update();

            Assert.Same(encounter, PlayerEncounter.Current);
            Assert.Same(encounter._mapEvent, MobileParty.MainParty.MapEvent);
            var (leaveShown, leave) = InvokeEncounterCondition(nameof(EncounterGameMenuBehavior.game_menu_encounter_leave_on_condition));
            Assert.True(leaveShown);
            Assert.True(leave.IsEnabled);
        }, disabledMethods);
        Server.Call(() => Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out _)));

        ReceiveWinWithLoot(client, context, BattleSideEnum.Attacker);
        AssertServerLootIsShownOnce(client);
    }

    /// <summary>The server accepts the player's simulation, and then the teammate gets into the battle's mission.</summary>
    private void StartOnServerWhileTeammateEnters(EnvironmentInstance client, MapEventContext context, string teammatePartyId)
    {
        var teammate = Clients.Last();
        RegisterAsPlayerParty("2", TestEnvironment.CreateRegisteredObject<Hero>(), teammatePartyId);
        TestEnvironment.ConnectRegisteredPlayer(teammate, "2");
        Server.Call(() => StartAcceptedSimulation(client, context), MapEventDisabledMethods);
        Server.SimulateMessage(teammate.NetPeer, new NetworkMissionEntered("2", context.MapEventId, 0));
    }

    /// <summary>Opens the player's own simulation or the one of a teammate, in the client's scope.</summary>
    private void StartSimulation(EnvironmentInstance client, string mapEventId, bool watchesTeammate)
    {
        if (watchesTeammate)
        {
            client.SimulateMessage(Server.NetPeer, new NetworkOpenBattleSimulation(mapEventId));
        }
        else
        {
            BattleSimulationReplay.Begin(mapEventId, spectator: false);
            PlayerEncounter.InitSimulation(null, null);
        }

        Assert.NotNull(PlayerEncounter.Current.BattleSimulation);
        // The game's troop setup, which the caller disables, ends by clearing the winner.
        PlayerEncounter.Current._mapEvent._battleState = BattleState.None;
    }

    /// <summary>The teammate cancels the simulation the player watches, or the player asks the server to cancel their own.</summary>
    private void CancelSimulation(
        EnvironmentInstance client, string mapEventId, bool watchesTeammate, IReadOnlyList<MethodBase> disabledMethods)
    {
        client.Call(() =>
        {
            if (watchesTeammate)
                client.SimulateMessage(Server.NetPeer, new NetworkBattleSimulationCancelled(mapEventId));
            else
                client.Resolve<INetwork>().SendAll(new NetworkCancelBattleSimulation(mapEventId));
        }, disabledMethods);
    }

    /// <summary>Asserts that a way out of the battle stays on offer, but can't be clicked while teammates still fight.</summary>
    private void AssertGreyedUntilTheMissionEnds(EnvironmentInstance client, string mapEventId, string conditionName)
    {
        client.Call(() =>
        {
            var battleModes = client.Resolve<IBattleModeRegistry>();
            battleModes.Begin(mapEventId, BattleStartMode.Mission);
            var (shown, args) = InvokeEncounterCondition(conditionName);
            Assert.True(shown);
            Assert.False(args.IsEnabled);

            battleModes.End();
            var (shownAfter, argsAfter) = InvokeEncounterCondition(conditionName);
            Assert.True(shownAfter);
            Assert.True(argsAfter.IsEnabled);
        }, MapEventDisabledMethods);
    }

    /// <summary>Gives the client the campaign map, whose ticks open the loot screens.</summary>
    private void AddMap(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            PlayerEncounter.Current._alternativeReceivedLootShips = new List<Ship>();
            PushMapState();
        }, MapEventDisabledMethods);
    }

    /// <summary>Only the server's loot waits. The prisoner screen opens first, then the item screen, and then the encounter closes.</summary>
    private void AssertServerLootIsShownOnce(EnvironmentInstance client)
    {
        BattleLootStaging.WithLootScreenStandIns(() => client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            Assert.NotNull(encounter);
            Assert.Equal(ServerItems, Assert.Single(encounter.RosterToReceiveLootItems).Amount);
            Assert.Equal(ServerFreedTroops, encounter.RosterToReceiveLootMembers.TotalManCount);
            Assert.Equal(1, encounter.RosterToReceiveLootPrisoners.TotalManCount);

            var states = Game.Current.GameStateManager;
            var mapState = states._gameStates.OfType<MapState>().Last();
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<PartyState>(states.ActiveState);

            CloseTopScreen();
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<InventoryState>(states.ActiveState);

            CloseTopScreen();
            mapState.OnMapModeTick(0.1f);
            Assert.Null(PlayerEncounter.Current);

            void CloseTopScreen() => states._gameStates.RemoveAt(states._gameStates.Count - 1);
        }, MapTickDisabledMethods));
    }

    /// <summary>Delivers the server's win with items, freed troops and one prisoner for the winner, then the removal of the battle.</summary>
    private void ReceiveWinWithLoot(EnvironmentInstance client, MapEventContext context, BattleSideEnum side)
    {
        var itemId = BattleLootStaging.CreateLootItem(TestEnvironment);
        var freedTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var prisonerId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        string? mapEventPartyId = null;
        ItemObject? item = null;
        client.Call(() =>
        {
            item = client.GetRegisteredObject<ItemObject>(itemId);
            var mapEvent = client.GetRegisteredObject<MapEvent>(context.MapEventId);
            var winner = mapEvent.GetMapEventSide(side).Parties.Single(party => party.Party == PartyBase.MainParty);
            Assert.True(client.ObjectManager.TryGetId(winner, out mapEventPartyId));
        }, MapEventDisabledMethods);

        client.SimulateMessage(Server.NetPeer, BattleLootStaging.CreateWinnerResult(
            context.MapEventId, mapEventPartyId!, side,
            item: new ItemRosterElement(item!, ServerItems),
            freedTroops: new TroopRosterElementData(client.GetHandle<CharacterObject>(freedTroopId), ServerFreedTroops, 0, 0),
            prisoners: new TroopRosterElementData(client.GetHandle<CharacterObject>(prisonerId), 1, 0, 0)));
        client.Call(() => client.SimulateMessage(Server.NetPeer, new NetworkDestroyInstance<MapEvent>(
            client.GetHandle<MapEvent>(context.MapEventId))), MapEventDisabledMethods);
    }

    private (EnvironmentInstance Client, MapEventContext Context) SeatAttacker() => SeatPlayerOn(BattleSideEnum.Attacker);

    private (EnvironmentInstance Client, MapEventContext Context) SeatPlayerOn(BattleSideEnum side)
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        SeatPlayer(client, "1", side == BattleSideEnum.Attacker ? context.AttackerPartyId : context.DefenderPartyId,
            context.MapEventId, side);
        return (client, context);
    }
}
