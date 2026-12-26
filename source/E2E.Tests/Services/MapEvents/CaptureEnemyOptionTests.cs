using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Registry.Auto;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.TroopRosters.Data;
using GameInterface.Tests.Utils;
using HarmonyLib;
using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// #5392: a player whose enemies are all wounded gets "Capture the enemy." in the encounter menu. The server
/// leaves a battle with a connected player to that player, so the click must end it as a win for their side.
/// </summary>
public class CaptureEnemyOptionTests : MapEventTestBase
{
    private const string CaptureOption = "capture_the_enemy";
    private const int WoundedEnemies = 5;
    private const int ServerItems = 2;
    private const int ServerFreedTroops = 2;

    public CaptureEnemyOptionTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void SideLeaderClick_EndsBattleAsWin(BattleSideEnum playerSide)
    {
        var context = CreateServerMapEvent();
        var (playerPartyId, enemyPartyId) = playerSide == BattleSideEnum.Attacker
            ? (context.AttackerPartyId, context.DefenderPartyId)
            : (context.DefenderPartyId, context.AttackerPartyId);
        WoundWholeParty(enemyPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", playerPartyId, context.MapEventId, playerSide);

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, playerPartyId, playerSide);
        AssertLootIsStaged(client);
    }

    [Fact]
    public void JoinerClick_EndsBattleAsWin()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        WoundWholeParty(context.DefenderPartyId);
        var leader = Clients.First();
        SeatPlayer(leader, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        var joiner = Clients.Last();
        SeatPlayer(joiner, "2", joinerPartyId, context.MapEventId, BattleSideEnum.Attacker);

        ClickCapture(joiner);

        AssertWonEverywhere(context.MapEventId, joinerPartyId, BattleSideEnum.Attacker, players: 2);
        AssertLootIsStaged(joiner);
        AssertLootIsStaged(leader);
    }

    /// <summary>
    /// The other clicks leave out the game's own rule for who gets which prisoner, so this one runs it. A player who
    /// retreated from the mission earlier takes the win with the click and gets them too.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Click_GivesThePlayerTheWoundedEnemies(bool hasRetreated)
    {
        var context = CreateServerMapEvent();
        var enemyTroopId = WoundWholeParty(context.DefenderPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        AddHealthyTroop(context.AttackerPartyId);
        Server.Call(() =>
        {
            var models = Campaign.Current.Models?.GetGameModels().ToList() ?? new List<GameModel>();
            models.Add(new DefaultBattleRewardModel());
            Campaign.Current._gameModels = new GameModels(models);
            if (hasRetreated)
            {
                Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(
                    Server.GetRegisteredObject<MapEvent>(context.MapEventId),
                    Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party);
            }
        });
        var withRealCapture = BattleResultDisabledMethods
            .Where(method => method.Name != nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties))
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyPrisoners"))
            .ToList();

        ClickCapture(client, withRealCapture);

        AssertLootIsStaged(client);
        client.Call(() =>
        {
            var prisoner = Assert.Single(PlayerEncounter.Current.RosterToReceiveLootPrisoners.GetTroopRoster());
            Assert.Same(client.GetRegisteredObject<CharacterObject>(enemyTroopId), prisoner.Character);
            Assert.Equal(WoundedEnemies, prisoner.Number);
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void Click_WhenTheServerStillHasHealthyEnemies_IsDeniedAndSaysWhy()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        // The enemy got a healthy soldier that this client has not heard of yet.
        AddHealthyTroop(context.DefenderPartyId);

        ClickCapture(client);

        AssertDenied(client, context.MapEventId, enemyCanFight: true, "str_coop_encounter_enemy_can_fight");
    }

    /// <summary>The click must not end the battle under a teammate, also when this player already won and left the mission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Click_WhileAMissionOwnsTheBattle_IsDeniedAndSaysWhy(bool isWaitingWinner)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        if (isWaitingWinner)
            Assert.Equal(PlayerEncounterState.ApplyResults,
                ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Attacker, wonMission: true));

        // The claim is taken on the server only, so this client's option is not greyed yet.
        Assert.True(ServerBattleModeArbiter.TryClaimMission(context.MapEventId));
        try
        {
            ClickCapture(client);

            AssertDenied(client, context.MapEventId, enemyCanFight: false, "str_coop_encounter_battle_underway");
        }
        finally
        {
            ServerBattleModeArbiter.Release(context.MapEventId);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Option_WhileTheBattleIsBeingFought_IsGreyed(bool isMission)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();

        client.Call(() =>
        {
            BattleModeRegistry.Begin(context.MapEventId, isMission ? BattleStartMode.Mission : BattleStartMode.Simulation);
            try
            {
                var (option, args) = GetCaptureOption();
                Assert.True(option.OnCondition(args));
                Assert.False(args.IsEnabled);
            }
            finally
            {
                BattleModeRegistry.End();
            }
        }, MapEventDisabledMethods);
    }

    /// <summary>On development an early winner got their loot at once, so leaving while they wait must not cost it.</summary>
    [Theory]
    [InlineData(nameof(EncounterGameMenuBehavior.game_menu_encounter_leave_on_condition))]
    [InlineData(nameof(EncounterGameMenuBehavior.game_menu_encounter_abandon_army_on_condition))]
    [InlineData(nameof(EncounterGameMenuBehavior.game_menu_sally_out_go_back_to_settlement_on_condition))]
    public void WaysOutOfTheBattle_WhileAWinnerWaitsForLoot_AreGreyedUntilTheMissionEnds(string conditionName)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        Assert.Equal(PlayerEncounterState.ApplyResults,
            ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Attacker, wonMission: true));

        client.Call(() =>
        {
            // The game's own check for "Leave..." reads the encountered party.
            PlayerEncounter.Current._encounteredParty = client.GetRegisteredObject<MobileParty>(context.DefenderPartyId).Party;
            BattleModeRegistry.Begin(context.MapEventId, BattleStartMode.Mission);
            try
            {
                Assert.False(IsEnabledAfterCondition(conditionName));
            }
            finally
            {
                BattleModeRegistry.End();
            }

            Assert.True(IsEnabledAfterCondition(conditionName));
        }, MapEventDisabledMethods);
    }

    private static bool IsEnabledAfterCondition(string conditionName)
    {
        var args = new MenuCallbackArgs((MenuContext)null!, null);
        AccessTools.Method(typeof(EncounterGameMenuBehavior), conditionName)
            .Invoke(new EncounterGameMenuBehavior(), new object[] { args });
        return args.IsEnabled;
    }

    /// <summary>Two winners click, and the report of the last mission member arrives right after. Each gets one result.</summary>
    [Fact]
    public void TwoWinnersAndTheLastReport_ConcludeOnceAtTheCurrentHostEpoch()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        WoundWholeParty(context.DefenderPartyId);
        var leader = Clients.First();
        SeatPlayer(leader, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        var joiner = Clients.Last();
        SeatPlayer(joiner, "2", joinerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        const int HostEpoch = 7;
        // A host assignment can remain after everyone left the mission.
        Server.Call(() => Server.Resolve<IBattleHostRegistry>().Set(
            context.MapEventId, new BattleHostAssignment("1", Array.Empty<string>(), HostEpoch)));
        Server.InternalMessages.Clear();

        foreach (var winner in new[] { leader, joiner })
        {
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
                winner.NetPeer, new NetworkRequestCaptureEnemy(context.MapEventId)), BattleResultDisabledMethods);
        }

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(HostEpoch, conclusion.HostEpoch);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new AuthoritativeBattleConclusionRequested(
            context.MapEventId, BattleState.AttackerVictory, HostEpoch)), BattleResultDisabledMethods);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker, players: 2);
    }

    [Fact]
    public void WinFromTheMenu_ShowsTheLootBeforeTheEncounterCloses()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        AddMapState(client);

        ReceiveWinWithLoot(client, context);

        AssertServerLootIsShownOnce(client);
    }

    /// <summary>
    /// A winner can leave the mission before the server concludes. They wait for the server's loot, because loot their own
    /// game makes has no prisoners and can differ from what the server gave their allies.
    /// </summary>
    [Theory]
    [InlineData(BattleSideEnum.Attacker, MapEvent.BattleTypes.FieldBattle)]
    [InlineData(BattleSideEnum.Defender, MapEvent.BattleTypes.Siege)]
    public void WinnerBackOnTheMapEarly_WaitsForTheServersLoot(BattleSideEnum side, MapEvent.BattleTypes battleType)
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        SeatPlayer(client, "1", side == BattleSideEnum.Attacker ? context.AttackerPartyId : context.DefenderPartyId,
            context.MapEventId, side);
        AddMapState(client);
        client.Call(() => client.GetRegisteredObject<MapEvent>(context.MapEventId).SetBattleType(battleType), MapEventDisabledMethods);

        Assert.Equal(PlayerEncounterState.ApplyResults, ApplyOwnWin(client, context.MapEventId, side, wonMission: true));

        ReceiveWinWithLoot(client, context, side);

        AssertServerLootIsShownOnce(client);
    }

    /// <summary>
    /// Everyone else can drop out of the mission before the host reports the win. The waiting winner, here a defender who gets
    /// no "Leave...", ends the battle with the button.
    /// </summary>
    [Fact]
    public void WaitingWinner_WhenNobodyIsLeftToReportTheWin_CanCaptureTheEnemy()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.AttackerPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", context.DefenderPartyId, context.MapEventId, BattleSideEnum.Defender);
        Assert.Equal(PlayerEncounterState.ApplyResults,
            ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Defender, wonMission: true));

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, context.DefenderPartyId, BattleSideEnum.Defender);
        AssertLootIsStaged(client);
    }

    /// <summary>Enemies who got away unhurt can be fought again. The new mission's result counts then, not the old win.</summary>
    [Fact]
    public void WaitingWinner_WhoFightsAgain_IsReadyForTheNewResult()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        Assert.Equal(PlayerEncounterState.ApplyResults,
            ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Attacker, wonMission: true));

        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(context.MapEventId);

            BattleMissionStartHandler.InitializePlayerEncounter(mapEvent);

            Assert.Equal(PlayerEncounterState.Wait, PlayerEncounter.Current.EncounterState);
            Assert.Null(PlayerEncounter.Current._campaignBattleResult);
            Assert.Equal(BattleState.None, mapEvent.BattleState);
        }, MapEventDisabledMethods);
    }

    /// <summary>The server ends a battle whose bandits surrendered only when the client's encounter finishes, so it can't wait.</summary>
    [Fact]
    public void WinWithoutAMission_DoesNotWaitForTheServer()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();

        Assert.Equal(PlayerEncounterState.PlayerVictory,
            ApplyOwnWin(client, context.MapEventId, BattleSideEnum.Attacker, wonMission: false));
    }

    /// <summary>Runs the client's own result step for a win the server has not concluded, and returns the step it ends on.</summary>
    private PlayerEncounterState ApplyOwnWin(EnvironmentInstance client, string mapEventId, BattleSideEnum side, bool wonMission)
    {
        var victory = side == BattleSideEnum.Attacker ? BattleState.AttackerVictory : BattleState.DefenderVictory;
        var reached = PlayerEncounterState.Begin;
        client.Call(() =>
        {
            client.GetRegisteredObject<MapEvent>(mapEventId)._battleState = victory;
            var encounter = PlayerEncounter.Current;
            encounter._campaignBattleResult = wonMission ? CampaignBattleResult.GetResult(victory) : null;
            encounter.EncounterState = PlayerEncounterState.ApplyResults;

            encounter.DoApplyMapEventResults();

            reached = encounter.EncounterState;
        }, MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(CampaignEventDispatcher), nameof(CampaignEventDispatcher.OnPlayerBattleEnd)))
            .Append(AccessTools.Method(typeof(MapEvent), nameof(MapEvent.CalculateAndCommitMapEventResults))));
        return reached;
    }

    /// <summary>Only the server's loot waits. The prisoner screen opens first, then the item screen, and then the encounter closes.</summary>
    private void AssertServerLootIsShownOnce(EnvironmentInstance client)
    {
        WithLootScreenStandIns(() => client.Call(() =>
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

            states._gameStates.RemoveAt(states._gameStates.Count - 1);
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<InventoryState>(states.ActiveState);

            states._gameStates.RemoveAt(states._gameStates.Count - 1);
            mapState.OnMapModeTick(0.1f);
            Assert.Null(PlayerEncounter.Current);
        }, MapTickDisabledMethods));
    }

    private void AddMapState(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            PlayerEncounter.Current._alternativeReceivedLootShips = new List<Ship>();
            var states = Game.Current.GameStateManager;
            states._gameStates.Add(states.CreateState<MapState>());
        }, MapEventDisabledMethods);
    }

    /// <summary>Delivers the server's win with items, freed troops and one prisoner for the winner, then the removal of the battle.</summary>
    private void ReceiveWinWithLoot(
        EnvironmentInstance client, MapEventContext context, BattleSideEnum side = BattleSideEnum.Attacker)
    {
        var freedTroopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var prisonerId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        string? mapEventPartyId = null;
        ItemObject? item = null;
        client.Call(() =>
        {
            item = client.GetRegisteredObject<ItemObject>(itemId);
            item.StringId = "capture_enemy_loot";
            MBObjectManager.Instance.RegisterObject(item);
            var mapEvent = client.GetRegisteredObject<MapEvent>(context.MapEventId);
            Assert.True(client.ObjectManager.TryGetId(mapEvent.GetMapEventSide(side).Parties.Single(), out mapEventPartyId));
        }, MapEventDisabledMethods);

        client.SimulateMessage(Server.NetPeer, new NetworkCommitMapEventResults(
            context.MapEventId,
            side,
            side,
            mapEventPartyId!,
            new NetworkPlayerLootData(
                new Dictionary<string, ItemRosterElement[]>
                {
                    { mapEventPartyId!, new[] { new ItemRosterElement(item!, ServerItems) } },
                },
                new Dictionary<string, TroopRosterData>
                {
                    {
                        mapEventPartyId!,
                        new TroopRosterData(new[]
                        {
                            new TroopRosterElementData(client.GetHandle<CharacterObject>(freedTroopId), ServerFreedTroops, 0, 0),
                        })
                    },
                },
                new Dictionary<string, TroopRosterData>
                {
                    {
                        mapEventPartyId!,
                        new TroopRosterData(new[]
                        {
                            new TroopRosterElementData(client.GetHandle<CharacterObject>(prisonerId), 1, 0, 0),
                        })
                    },
                })));
        client.Call(() => client.SimulateMessage(Server.NetPeer, new NetworkDestroyInstance<MapEvent>(
            client.GetHandle<MapEvent>(context.MapEventId))), MapEventDisabledMethods);
    }

    private (EnvironmentInstance Client, MapEventContext Context) SeatAttackerAgainstWoundedEnemy()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.DefenderPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        return (client, context);
    }

    /// <summary>Makes the party a connected player's, with that client standing in the battle's encounter menu.</summary>
    private void SeatPlayer(EnvironmentInstance client, string controllerId, string partyId, string mapEventId, BattleSideEnum side)
    {
        RegisterAsPlayerParty(controllerId, TestEnvironment.CreateRegisteredObject<Hero>(), partyId);
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);
        encounter.PlayerSide = side;
        EnableHeadlessEncounterFinish(client);
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            AddVanillaMenu(new EncounterGameMenuBehavior(), "encounter", (CaptureOption, "Capture the enemy.", false));
        }, MapEventDisabledMethods);
    }

    /// <summary>Adds one healthy soldier to the party, on the server only.</summary>
    private void AddHealthyTroop(string partyId)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster
                    .AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1);
            }
        }, MapEventDisabledMethods);
    }

    /// <summary>Leaves only wounded regulars in the party on every instance, as a finished fight does, and returns their troop's id.</summary>
    private string WoundWholeParty(string partyId)
    {
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var party = instance.GetRegisteredObject<MobileParty>(partyId).Party;
                using (new AllowedThread())
                {
                    party.MemberRoster.Clear();
                    party.MemberRoster.AddToCounts(instance.GetRegisteredObject<CharacterObject>(troopId),
                        WoundedEnemies, woundedCount: WoundedEnemies);
                }

                Assert.Equal(WoundedEnemies, party.MemberRoster.TotalManCount);
                Assert.Equal(0, party.NumberOfHealthyMembers);
            }, MapEventDisabledMethods);
        }

        return troopId;
    }

    /// <summary>Clicks vanilla's own option, which must be on offer first.</summary>
    private void ClickCapture(EnvironmentInstance client, IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
        {
            var (option, args) = GetCaptureOption();
            Assert.True(option.OnCondition(args));
            Assert.True(args.IsEnabled);

            option.OnConsequence(args);
        }, disabledMethods ?? BattleResultDisabledMethods);
    }

    private static (GameMenuOption Option, MenuCallbackArgs Args) GetCaptureOption()
    {
        var option = Campaign.Current.GameMenuManager.GetGameMenu("encounter").MenuOptions
            .Single(o => o.IdString == CaptureOption);
        return (option, new MenuCallbackArgs((MenuContext)null!, option.Text));
    }

    private void AssertDenied(EnvironmentInstance client, string mapEventId, bool enemyCanFight, string textId)
    {
        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.Equal(enemyCanFight, denied.EnemyCanFight);
        var shown = Assert.Single(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
        Assert.Contains($"{{={textId}}}", shown.Text.Value);

        Assert.Empty(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Server.Call(() => Assert.Equal(
            BattleState.None, Server.GetRegisteredObject<MapEvent>(mapEventId).BattleState), MapEventDisabledMethods);
    }

    /// <summary>The won battle is gone, but the encounter waits so the player still gets the prisoners and loot.</summary>
    private void AssertLootIsStaged(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Equal(PlayerEncounterState.CaptureHeroes, PlayerEncounter.Current.EncounterState);
        }, MapEventDisabledMethods);
    }

    private void AssertWonEverywhere(string mapEventId, string winnerPartyId, BattleSideEnum winningSide, int players = 1)
    {
        // A battle that is merely left ends too, but commits no result. Every player gets one, for their own party.
        var results = Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>().ToArray();
        Assert.Equal(players, results.Length);
        Assert.Equal(players, results.Select(result => result.PlayerMapEventPartyId).Distinct().Count());
        Assert.All(results, result => Assert.Equal(winningSide, result.WinningSide));

        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(mapEventId, out _), "the battle should be over");
                Assert.Null(instance.GetRegisteredObject<MobileParty>(winnerPartyId).Party.MapEventSide);
            }, MapEventDisabledMethods);
        }
    }
}
