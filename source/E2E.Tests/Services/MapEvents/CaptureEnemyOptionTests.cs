using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Participation;
using HarmonyLib;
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
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>
/// #5392: a player whose enemies are all wounded gets "Capture the enemy." in the encounter menu. The server doesn't end a
/// battle with a connected player by itself, so the click has to ask for it and must end it as a win for their side.
/// </summary>
public class CaptureEnemyOptionTests : MapEventTestBase
{
    private const string CaptureOption = "capture_the_enemy";
    private const string LeaveOption = "leave";
    private const string AbandonArmyOption = "abandon_army";
    private const int WoundedEnemies = 5;

    public CaptureEnemyOptionTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData(BattleSideEnum.Attacker)]
    [InlineData(BattleSideEnum.Defender)]
    public void SideLeaderClick_EndsBattleAsWin(BattleSideEnum playerSide)
    {
        var context = CreateServerMapEvent();
        var playerPartyId = context.AttackerPartyId;
        var enemyPartyId = context.DefenderPartyId;
        if (playerSide == BattleSideEnum.Defender)
        {
            playerPartyId = context.DefenderPartyId;
            enemyPartyId = context.AttackerPartyId;
        }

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

    [Fact]
    public void Click_LetsThePlayerCollectTheWoundedEnemies()
    {
        var context = CreateServerMapEvent();
        var enemyTroopId = WoundWholeParty(context.DefenderPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        AddHealthyTroop(context.AttackerPartyId);
        Server.Call(() => AddGameModel(new DefaultBattleRewardModel()));

        ClickCapture(client, RealCaptureDisabledMethods);

        AssertLootIsStaged(client);
        AssertGetsAllPrisoners(client, enemyTroopId);
        AssertPrisonerScreenOpensAndEncounterCloses(client);
    }

    /// <summary>A click takes the win, so it also makes up for an earlier mission retreat, but only for who clicked.</summary>
    [Fact]
    public void Click_AfterBothPlayersRetreated_GivesOnlyTheClickerThePrisoners()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        var enemyTroopId = WoundWholeParty(context.DefenderPartyId);
        var leader = Clients.First();
        SeatPlayer(leader, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        var joiner = Clients.Last();
        SeatPlayer(joiner, "2", joinerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        foreach (var partyId in new[] { context.AttackerPartyId, joinerPartyId })
        {
            AddHealthyTroop(partyId);
            MarkRetreated(context.MapEventId, partyId);
        }

        Server.Call(() => AddGameModel(new DefaultBattleRewardModel()));

        var joinerMapEventPartyId = GetServerMapEventPartyId(context.MapEventId, joinerPartyId);

        ClickCapture(joiner, RealCaptureDisabledMethods);

        AssertGetsAllPrisoners(joiner, enemyTroopId);
        leader.Call(() => Assert.Equal(0, PlayerEncounter.Current.RosterToReceiveLootPrisoners.TotalManCount), MapEventDisabledMethods);
        // The server itself gave them out that way, not only this client's own view of it.
        Assert.All(Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>(), result =>
            Assert.Equal(joinerMapEventPartyId, Assert.Single(result.PlayerLootData.LootedPrisoners.Keys)));
    }

    /// <summary>An enemy on a raft can't fight, even with healthy men.</summary>
    [Fact]
    public void Click_WhenTheHealthyEnemyIsOnARaft_EndsBattleAsWin()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.DefenderPartyId);
        AddHealthyTroop(context.DefenderPartyId);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() => instance.GetRegisteredObject<MobileParty>(context.DefenderPartyId)._isInRaftState = true,
                MapEventDisabledMethods);
        }

        AssertHealthyCount(Server, context.DefenderPartyId, 1);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker);
        AssertLootIsStaged(client);
    }

    [Fact]
    public void Click_WhenTheServerStillHasAHealthyEnemy_IsDeniedAndSaysWhy()
    {
        var context = CreateServerMapEvent();
        var secondEnemyPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Defender);
        WoundWholeParty(context.DefenderPartyId);
        WoundWholeParty(secondEnemyPartyId);
        var client = Clients.First();
        SeatPlayer(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        // Not the enemy leader but the party beside it got a healthy soldier, and this client has not heard of it yet.
        AddHealthyTroop(secondEnemyPartyId);
        AssertHealthyCount(Server, secondEnemyPartyId, 1);
        AssertHealthyCount(client, secondEnemyPartyId, 0);

        ClickCapture(client);

        AssertDenied(client, context.MapEventId, CaptureEnemyDeniedReason.EnemyCanFight, "str_coop_encounter_enemy_can_fight");
    }

    [Theory]
    [InlineData(true, CaptureEnemyDeniedReason.MissionUnderway, "str_coop_encounter_battle_underway")]
    [InlineData(false, CaptureEnemyDeniedReason.SimulationUnderway, "str_coop_encounter_simulation_underway")]
    public void Click_WhileTheBattleIsBeingFought_IsDeniedAndSaysWhy(bool isMission, CaptureEnemyDeniedReason reason, string textId)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        // The claim is taken on the server only, so this client's option is not greyed yet.
        Assert.True(isMission
            ? ServerBattleModeArbiter.TryClaimMission(context.MapEventId)
            : ServerBattleModeArbiter.TryClaimSimulation(context.MapEventId));
        try
        {
            ClickCapture(client);

            AssertDenied(client, context.MapEventId, reason, textId);
        }
        finally
        {
            ServerBattleModeArbiter.Release(context.MapEventId);
        }
    }

    [Fact]
    public void GetDeniedReason_NamesTheHealthyEnemyBeforeTheFight()
    {
        Assert.Equal(CaptureEnemyDeniedReason.EnemyCanFight, CaptureEnemyHandler.GetDeniedReason(true, BattleStartMode.Mission));
        Assert.Equal(CaptureEnemyDeniedReason.MissionUnderway, CaptureEnemyHandler.GetDeniedReason(false, BattleStartMode.Mission));
        Assert.Null(CaptureEnemyHandler.GetDeniedReason(false, BattleStartMode.Unclaimed));
    }

    /// <summary>A player who leaves before the server has answered would lose the prisoners and the loot.</summary>
    [Theory]
    [InlineData(LeaveOption)]
    [InlineData(AbandonArmyOption)]
    public void WayOut_WhileTheServerHasNotAnswered_SaysWaitAndKeepsTheLoot(string optionId)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        var request = ClickCaptureWithoutAnswer(client);

        client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            ClickOption(optionId);
            Assert.Same(encounter, PlayerEncounter.Current);
        }, WithoutNetworkDelivery());

        var shown = Assert.Single(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
        Assert.Contains("{=str_coop_encounter_battle_ending}", shown.Text.Value);

        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), BattleResultDisabledMethods);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker);
        AssertLootIsStaged(client);
    }

    /// <summary>The server does nothing with a request from a party it no longer has in the battle, but still answers it.</summary>
    [Fact]
    public void DroppedRequest_FreesTheMenuAgain()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        var request = ClickCaptureWithoutAnswer(client);
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party._mapEventSide = null;
            }
        }, WithoutNetworkDelivery());

        Server.Call(() => Server.SimulateMessage(client.NetPeer, request), BattleResultDisabledMethods);

        Assert.Null(Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyAnswered>()).DeniedReason);
        Assert.Empty(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Empty(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
        AssertMenuIsFree(client);
    }

    [Theory]
    [InlineData(true, "str_coop_encounter_battle_underway")]
    [InlineData(false, "str_coop_encounter_simulation_underway")]
    public void Option_WhileTheBattleIsBeingFought_IsGreyedAndSaysWhy(bool isMission, string textId)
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
                Assert.Contains($"{{={textId}}}", args.Tooltip.Value);
            }
            finally
            {
                BattleModeRegistry.End();
            }
        }, MapEventDisabledMethods);
    }

    /// <summary>Two players on the same side can click before either hears that the battle is over.</summary>
    [Fact]
    public void TwoClicks_ConcludeOnceAtTheCurrentHostEpoch()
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

        foreach (var player in new[] { leader, joiner })
        {
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
                player.NetPeer, new NetworkRequestCaptureEnemy(context.MapEventId)), BattleResultDisabledMethods);
        }

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(HostEpoch, conclusion.HostEpoch);
        Assert.Equal(new CaptureEnemyDeniedReason?[] { null, null },
            Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyAnswered>().Select(answer => answer.DeniedReason));

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker, players: 2);
    }

    [Fact]
    public void Click_ClosesTheEncounterOfABeatenPlayer()
    {
        var (winner, context) = SeatAttackerAgainstWoundedEnemy();
        var loser = Clients.Last();
        SeatPlayer(loser, "2", context.DefenderPartyId, context.MapEventId, BattleSideEnum.Defender);

        ClickCapture(winner);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker, players: 2);
        AssertLootIsStaged(winner);
        AssertEncounterIsClosed(loser);
    }

    /// <summary>Only the click keeps the encounter open. Any other win of a field battle still closes it.</summary>
    [Fact]
    public void WinWithoutAClick_ClosesTheEncounter()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new AuthoritativeBattleConclusionRequested(
            context.MapEventId, BattleState.AttackerVictory, hostEpoch: 0)), BattleResultDisabledMethods);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker);
        AssertEncounterIsClosed(client);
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
        // Vanilla sets this list in a field initializer, which the mock leaves out.
        encounter._alternativeReceivedLootShips = new List<Ship>();
        EnableHeadlessEncounterFinish(client);
        client.Call(() =>
        {
            Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId);
            AddVanillaMenu(new EncounterGameMenuBehavior(), "encounter",
                (CaptureOption, "Capture the enemy.", false),
                (LeaveOption, "Leave...", true),
                (AbandonArmyOption, "Abandon army.", true));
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
                AddTroop(Server, partyId, troopId, count: 1, wounded: 0);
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
                    AddTroop(instance, partyId, troopId, count: WoundedEnemies, wounded: WoundedEnemies);
                }

                Assert.Equal(WoundedEnemies, party.MemberRoster.TotalManCount);
                Assert.Equal(0, party.NumberOfHealthyMembers);
            }, MapEventDisabledMethods);
        }

        return troopId;
    }

    private void MarkRetreated(string mapEventId, string partyId)
    {
        Server.Call(() =>
        {
            var tracker = Server.Resolve<IRetreatedMapEventPartyTracker>();
            var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
            var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
            tracker.MarkRetreated(mapEvent, party);
            Assert.True(tracker.IsRetreated(mapEvent, party));
        });
    }

    private string GetServerMapEventPartyId(string mapEventId, string partyId)
    {
        string? mapEventPartyId = null;
        Server.Call(() =>
        {
            var party = Server.GetRegisteredObject<MobileParty>(partyId).Party;
            var mapEventParty = Server.GetRegisteredObject<MapEvent>(mapEventId).AttackerSide.Parties.Single(p => p.Party == party);
            Assert.True(Server.ObjectManager.TryGetId(mapEventParty, out mapEventPartyId));
        });
        return mapEventPartyId!;
    }

    /// <summary>
    /// Runs the game's own rule for who gets which prisoner. The other loot steps stay off: they need item and troop
    /// data the harness campaign doesn't have. The base list only switches off vanilla's versions; these three are the co-op
    /// server's own.
    /// </summary>
    private IReadOnlyList<MethodBase> RealCaptureDisabledMethods => BattleResultDisabledMethods
        .Where(method => method.Name != nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyCasualties"))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyItems"))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyPrisoners"))
        .ToList();

    /// <summary>Clicks vanilla's own option, which must be on offer first.</summary>
    private void ClickCapture(EnvironmentInstance client, IReadOnlyList<MethodBase>? disabledMethods = null)
    {
        client.Call(() =>
        {
            var (option, args) = GetCaptureOption();
            Assert.True(option.OnCondition(args));
            Assert.True(args.IsEnabled);

            ClickOption(CaptureOption);
        }, disabledMethods ?? BattleResultDisabledMethods);
        Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCaptureEnemy>());
    }

    /// <summary>Clicks while the server can't hear it yet, and returns the request to deliver later.</summary>
    private NetworkRequestCaptureEnemy ClickCaptureWithoutAnswer(EnvironmentInstance client)
    {
        ClickCapture(client, WithoutNetworkDelivery());
        return Assert.Single(client.NetworkSentMessages.GetMessages<NetworkRequestCaptureEnemy>());
    }

    /// <summary>Runs the option the way the menu does on a click.</summary>
    private static void ClickOption(string optionId)
    {
        var context = Game.Current.ObjectManager.CreateObject<MenuContext>();
        context.GameMenu = Campaign.Current.GameMenuManager.GetGameMenu("encounter");
        context.GameMenu.MenuOptions.Single(o => o.IdString == optionId).RunConsequence(context);
    }

    private static (GameMenuOption Option, MenuCallbackArgs Args) GetCaptureOption()
    {
        var option = Campaign.Current.GameMenuManager.GetGameMenu("encounter").MenuOptions
            .Single(o => o.IdString == CaptureOption);
        return (option, new MenuCallbackArgs((MenuContext)null!, option.Text));
    }

    private void AssertHealthyCount(EnvironmentInstance instance, string partyId, int expected) => instance.Call(() =>
        Assert.Equal(expected, instance.GetRegisteredObject<MobileParty>(partyId).Party.NumberOfHealthyMembers), MapEventDisabledMethods);

    private void AssertDenied(EnvironmentInstance client, string mapEventId, CaptureEnemyDeniedReason reason, string textId)
    {
        var answer = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyAnswered>());
        Assert.Equal(reason, answer.DeniedReason);
        var shown = Assert.Single(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
        Assert.Contains($"{{={textId}}}", shown.Text.Value);

        Assert.Empty(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkEnemyCaptured>());
        Server.Call(() => Assert.Equal(
            BattleState.None, Server.GetRegisteredObject<MapEvent>(mapEventId).BattleState), MapEventDisabledMethods);
        AssertMenuIsFree(client);
    }

    /// <summary>A menu that still waits would swallow the click, so a second request proves it is free.</summary>
    private void AssertMenuIsFree(EnvironmentInstance client)
    {
        client.NetworkSentMessages.Clear();
        ClickCaptureWithoutAnswer(client);
    }

    /// <summary>The won battle is gone, but the encounter waits so the player still gets the prisoners and loot.</summary>
    private void AssertLootIsStaged(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            Assert.NotNull(PlayerEncounter.Current);
            Assert.Equal(PlayerEncounterState.CaptureHeroes, PlayerEncounter.Current.EncounterState);
            Assert.False(client.Resolve<ICaptureEnemyTracker>().IsWaiting(PlayerEncounter.Current));
        }, MapEventDisabledMethods);
    }

    private void AssertEncounterIsClosed(EnvironmentInstance client) =>
        client.Call(() => Assert.Null(PlayerEncounter.Current), MapEventDisabledMethods);

    private void AssertGetsAllPrisoners(EnvironmentInstance client, string enemyTroopId)
    {
        client.Call(() =>
        {
            var prisoner = Assert.Single(PlayerEncounter.Current.RosterToReceiveLootPrisoners.GetTroopRoster());
            Assert.Same(client.GetRegisteredObject<CharacterObject>(enemyTroopId), prisoner.Character);
            Assert.Equal(WoundedEnemies, prisoner.Number);
        }, MapEventDisabledMethods);
    }

    /// <summary>Back on the map the prisoner screen opens, and closing it ends the encounter.</summary>
    private void AssertPrisonerScreenOpensAndEncounterCloses(EnvironmentInstance client)
    {
        var harmony = PatchLootScreens();
        try
        {
            client.Call(() =>
            {
                var states = Game.Current.GameStateManager;
                var mapState = states.CreateState<MapState>();
                states._gameStates.Add(mapState);

                mapState.OnMapModeTick(0.1f);
                Assert.IsType<PartyState>(states.ActiveState);
                // While the screen is open, a tick must not move the encounter on.
                mapState.OnMapModeTick(0.1f);
                Assert.NotNull(PlayerEncounter.Current);

                // The player closes the prisoner screen.
                states._gameStates.RemoveAt(states._gameStates.Count - 1);
                mapState.OnMapModeTick(0.1f);
                Assert.Null(PlayerEncounter.Current);
            }, MapTickDisabledMethods);
        }
        finally { harmony.UnpatchAll(harmony.Id); }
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
