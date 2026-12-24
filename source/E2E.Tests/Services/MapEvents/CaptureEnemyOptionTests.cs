using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using GameInterface.Registry.Auto;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Data;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.TroopRosters.Data;
using HarmonyLib;
using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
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
/// #5392: a player whose enemies are all wounded gets "Capture the enemy." in the encounter menu. The server
/// leaves a battle with a connected player to that player, so the click must end it as a win for their side.
/// </summary>
public class CaptureEnemyOptionTests : MapEventTestBase
{
    private const string CaptureOption = "capture_the_enemy";
    private const int OwnGrain = 3;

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

        AssertWonEverywhere(context.MapEventId, joinerPartyId, BattleSideEnum.Attacker);
        AssertLootIsStaged(joiner);
        AssertLootIsStaged(leader);
    }

    [Fact]
    public void Click_WhenTheServerStillHasHealthyEnemies_IsDeniedAndSaysWhy()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        // The enemy got a healthy soldier that this client has not heard of yet.
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        Server.Call(() =>
        {
            using (new AllowedThread())
            {
                Server.GetRegisteredObject<MobileParty>(context.DefenderPartyId).MemberRoster
                    .AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1);
            }
        }, MapEventDisabledMethods);

        ClickCapture(client);

        AssertDenied(client, context.MapEventId, enemyCanFight: true, "str_coop_encounter_enemy_can_fight");
    }

    [Fact]
    public void Click_WhileAMissionOwnsTheBattle_IsDeniedAndSaysWhy()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();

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

    [Fact]
    public void TwoRequests_ConcludeOnceAtTheCurrentHostEpoch()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        const int HostEpoch = 7;
        // A host assignment can remain after everyone left the mission.
        Server.Call(() => Server.Resolve<IBattleHostRegistry>().Set(
            context.MapEventId, new BattleHostAssignment("1", Array.Empty<string>(), HostEpoch)));
        Server.InternalMessages.Clear();

        for (int i = 0; i < 2; i++)
        {
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
                client.NetPeer, new NetworkRequestCaptureEnemy(context.MapEventId)), BattleResultDisabledMethods);
        }

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<AuthoritativeBattleConclusionRequested>());
        Assert.Equal(HostEpoch, conclusion.HostEpoch);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker);
    }

    [Fact]
    public void WinFromTheMenu_ShowsPrisonersBeforeTheEncounterCloses()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        AddMapState(client);

        ReceiveWinWithOnePrisoner(client, context);

        AssertPrisonersThenClosed(client);
    }

    /// <summary>
    /// A winner who left the mission before the server concluded is still in the talk with the lord they helped. No screen
    /// showed their own loot yet, so they get the server's set in its place.
    /// </summary>
    [Fact]
    public void WinnerStillInTheVictoryTalk_GetsTheServersLootInstead()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        AddMapState(client);
        SetOwnLoot(client, PlayerEncounterState.PlayerVictory);

        ReceiveWinWithOnePrisoner(client, context);

        client.Call(() => Assert.Empty(PlayerEncounter.Current.RosterToReceiveLootItems), MapEventDisabledMethods);
        AssertPrisonersThenClosed(client);
    }

    /// <summary>
    /// A winner who left the mission before the server concluded is already on their own loot, so they keep it and the
    /// server's results must not add a second set.
    /// </summary>
    [Fact]
    public void WinnerAlreadyOnTheirOwnLoot_KeepsItAndGetsNoSecondSet()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        AddMapState(client);
        SetOwnLoot(client, PlayerEncounterState.LootInventory);

        ReceiveWinWithOnePrisoner(client, context);

        client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            Assert.NotNull(encounter);
            Assert.Equal(PlayerEncounterState.LootInventory, encounter.EncounterState);
            Assert.Equal(OwnGrain, Assert.Single(encounter.RosterToReceiveLootItems).Amount);
            Assert.Equal(0, encounter.RosterToReceiveLootPrisoners.TotalManCount);
        }, MapEventDisabledMethods);
    }

    /// <summary>Puts the client on a result step with loot it generated itself.</summary>
    private void SetOwnLoot(EnvironmentInstance client, PlayerEncounterState step)
    {
        client.Call(() =>
        {
            using (new AllowedThread())
            {
                PlayerEncounter.Current.EncounterState = step;
                PlayerEncounter.Current.RosterToReceiveLootItems.AddToCounts(DefaultItems.Grain, OwnGrain);
            }
        }, MapEventDisabledMethods);
    }

    private void AssertPrisonersThenClosed(EnvironmentInstance client)
    {
        RunOnTheMap(client, (states, mapState) =>
        {
            mapState.OnMapModeTick(0.1f);
            Assert.IsType<PartyState>(states.ActiveState);
            Assert.NotNull(PlayerEncounter.Current);

            states._gameStates.RemoveAt(states._gameStates.Count - 1);
            mapState.OnMapModeTick(0.1f);
            Assert.Null(PlayerEncounter.Current);
        });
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

    /// <summary>Delivers the server's win with one prisoner for the attacker, then the removal of the battle.</summary>
    private void ReceiveWinWithOnePrisoner(EnvironmentInstance client, MapEventContext context)
    {
        var prisonerId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        string? mapEventPartyId = null;
        client.Call(() =>
        {
            var mapEvent = client.GetRegisteredObject<MapEvent>(context.MapEventId);
            Assert.True(client.ObjectManager.TryGetId(mapEvent.AttackerSide.Parties.Single(), out mapEventPartyId));
        }, MapEventDisabledMethods);

        client.SimulateMessage(Server.NetPeer, new NetworkCommitMapEventResults(
            context.MapEventId,
            BattleSideEnum.Attacker,
            BattleSideEnum.Attacker,
            mapEventPartyId!,
            new NetworkPlayerLootData(
                new Dictionary<string, ItemRosterElement[]>(),
                new Dictionary<string, TroopRosterData>(),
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

    /// <summary>Runs map ticks on the client with a stand-in for the prisoner screen.</summary>
    private void RunOnTheMap(EnvironmentInstance client, Action<GameStateManager, MapState> ticks)
    {
        var harmony = new Harmony($"capture-enemy-loot.{Guid.NewGuid()}");
        harmony.Patch(AccessTools.Method(typeof(PartyScreenHelper), nameof(PartyScreenHelper.OpenScreenAsLoot)),
            prefix: new HarmonyMethod(typeof(MapEventTestBase), nameof(OpenLootPartyScreen)));
        try
        {
            client.Call(() =>
            {
                var states = Game.Current.GameStateManager;
                ticks(states, states._gameStates.OfType<MapState>().Last());
            }, MapTickDisabledMethods);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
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

    /// <summary>Leaves only wounded regulars in the party on every instance, as a finished fight does.</summary>
    private void WoundWholeParty(string partyId)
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
                    party.MemberRoster.AddToCounts(instance.GetRegisteredObject<CharacterObject>(troopId), 5, woundedCount: 5);
                }

                Assert.Equal(5, party.MemberRoster.TotalManCount);
                Assert.Equal(0, party.NumberOfHealthyMembers);
            }, MapEventDisabledMethods);
        }
    }

    /// <summary>Clicks vanilla's own option, which must be on offer first.</summary>
    private void ClickCapture(EnvironmentInstance client)
    {
        client.Call(() =>
        {
            var (option, args) = GetCaptureOption();
            Assert.True(option.OnCondition(args));
            Assert.True(args.IsEnabled);

            option.OnConsequence(args);
        }, BattleResultDisabledMethods);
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

    private void AssertWonEverywhere(string mapEventId, string winnerPartyId, BattleSideEnum winningSide)
    {
        // A battle that is merely left ends too, but commits no result.
        var results = Server.NetworkSentMessages.GetMessages<NetworkCommitMapEventResults>().ToArray();
        Assert.NotEmpty(results);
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
