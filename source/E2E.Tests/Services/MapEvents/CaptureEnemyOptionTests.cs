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
using GameInterface.Tests.Utils;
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
using TaleWorlds.CampaignSystem.Party;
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
    private const int WoundedEnemies = 5;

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
        WoundWholeParty(enemyPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", playerPartyId, context.MapEventId, playerSide);

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, playerPartyId, playerSide);
        AssertLootIsStaged(client);
    }

    [Fact]
    public void JoinerClick_EndsBattleAsWin()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        var leader = Clients.First();
        SeatPlayerAtMenu(leader, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        var joiner = Clients.Last();
        SeatPlayerAtMenu(joiner, "2", joinerPartyId, context.MapEventId, BattleSideEnum.Attacker);

        ClickCapture(joiner);

        AssertWonEverywhere(context.MapEventId, joinerPartyId, BattleSideEnum.Attacker, players: 2);
        AssertLootIsStaged(joiner);
        AssertLootIsStaged(leader);
    }

    /// <summary>Vanilla offers the option against healthy enemies on a raft too, so the server must agree.</summary>
    [Fact]
    public void Click_AgainstAHealthyEnemyOnARaft_EndsBattleAsWin()
    {
        var context = CreateServerMapEvent();
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        foreach (var instance in Clients.Prepend(Server))
        {
            instance.Call(() =>
            {
                var enemy = instance.GetRegisteredObject<MobileParty>(context.DefenderPartyId);
                enemy._isInRaftState = true;
                Assert.True(enemy.Party.NumberOfHealthyMembers > 0);
            }, MapEventDisabledMethods);
        }

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker);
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
        var enemyTroopId = WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        AddHealthyTroop(context.AttackerPartyId);
        UseRealBattleRewardModel();
        if (hasRetreated)
        {
            Server.Call(() => Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(
                Server.GetRegisteredObject<MapEvent>(context.MapEventId),
                Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party));
        }

        ClickCapture(client, RealCaptureDisabledMethods);

        AssertLootIsStaged(client);
        client.Call(() =>
        {
            var prisoner = Assert.Single(PlayerEncounter.Current.RosterToReceiveLootPrisoners.GetTroopRoster());
            Assert.Same(client.GetRegisteredObject<CharacterObject>(enemyTroopId), prisoner.Character);
            Assert.Equal(WoundedEnemies, prisoner.Number);
        }, MapEventDisabledMethods);
    }

    /// <summary>
    /// The server could not write the win, so the player is told, and one who retreated still has no share in a teammate's
    /// later win.
    /// </summary>
    [Fact]
    public void Click_WhenTheServerCannotWriteTheWin_SaysWhyAndKeepsTheRetreat()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        AddHealthyTroop(context.AttackerPartyId);
        Server.Call(() => Server.Resolve<IRetreatedMapEventPartyTracker>().MarkRetreated(
            Server.GetRegisteredObject<MapEvent>(context.MapEventId),
            Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party));

        ClickCapture(client, BattleResultDisabledMethods
            .Append(AccessTools.PropertySetter(typeof(MapEvent), nameof(MapEvent.BattleState))).ToList());

        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.False(conclusion.Applied);
        AssertDenialIsShown(client, BattleConclusionDeniedReason.WinNotWritten, "str_coop_encounter_capture_failed");
        Server.Call(() => Assert.True(Server.Resolve<IRetreatedMapEventPartyTracker>().IsRetreated(
            Server.GetRegisteredObject<MapEvent>(context.MapEventId),
            Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId).Party)));
    }

    /// <summary>One enemy party that can fight is enough, also when it doesn't lead its side.</summary>
    [Fact]
    public void Click_WhenTheServerStillHasHealthyEnemies_IsDeniedAndSaysWhy()
    {
        var context = CreateServerMapEvent();
        // Joins before the player is seated. Later the server keeps AI parties out of the player's battle.
        var secondEnemyPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Defender);
        WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        WoundWholeParty(secondEnemyPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        // The enemy got a healthy soldier that this client has not heard of yet.
        AddHealthyTroop(secondEnemyPartyId);

        ClickCapture(client);

        AssertDenied(client, context.MapEventId, BattleConclusionDeniedReason.EnemyCanFight, "str_coop_encounter_enemy_can_fight");
    }

    /// <summary>The refused option was on offer from old information, so the open menu has to check its options again.</summary>
    [Fact]
    public void DeniedClick_ChecksTheOpenMenusOptionsAgain()
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        AddHealthyTroop(context.DefenderPartyId);
        var checks = 0;
        client.Call(() =>
        {
            new CampaignGameStarter(Campaign.Current.GameMenuManager, Campaign.Current.ConversationManager)
                .AddGameMenuOption("encounter", "counted", "Counted", _ => { checks++; return true; }, _ => { });
            PushMapState(openMenuId: "encounter");
        }, MapEventDisabledMethods);

        ClickCapture(client);

        Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.True(checks > 0, "the denial should check the open menu's options again");
    }

    /// <summary>The click must not end the battle under a teammate, also when this player already won and left the mission.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Click_WhileAMissionOwnsTheBattle_IsDeniedAndSaysWhy(bool isWaitingWinner)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();
        if (isWaitingWinner)
            WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Attacker);

        // The claim is taken on the server only, so this client's option is not greyed yet.
        Assert.True(ServerBattleModeArbiter.TryClaimMission(context.MapEventId));
        try
        {
            ClickCapture(client);

            AssertDenied(client, context.MapEventId, BattleConclusionDeniedReason.BattleUnderway, "str_coop_encounter_battle_underway");
        }
        finally
        {
            ServerBattleModeArbiter.Release(context.MapEventId);
        }
    }

    /// <summary>A player can only end their own battle, also when the enemies in both battles are all wounded.</summary>
    [Fact]
    public void RequestForAnotherBattle_IsIgnored()
    {
        var otherBattle = CreateServerMapEvent();
        WoundWholeParty(otherBattle.DefenderPartyId, WoundedEnemies);
        var (client, _) = SeatAttackerAgainstWoundedEnemy();

        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
            client.NetPeer, new NetworkRequestCaptureEnemy(otherBattle.MapEventId)), BattleResultDisabledMethods);

        Assert.Empty(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Option_WhileTheBattleIsBeingFought_IsGreyed(bool isMission)
    {
        var (client, context) = SeatAttackerAgainstWoundedEnemy();

        client.Call(() =>
        {
            client.Resolve<IBattleModeRegistry>().Begin(
                context.MapEventId, isMission ? BattleStartMode.Mission : BattleStartMode.Simulation);
            var (option, args) = GetCaptureOption();
            Assert.True(option.OnCondition(args));
            Assert.False(args.IsEnabled);
        }, MapEventDisabledMethods);
    }

    /// <summary>Both players of the side click, and a mission's conclusion arrives right after. Each player gets one result.</summary>
    [Fact]
    public void TwoCaptureRequestsAndALateConclusion_EndTheBattleOnce()
    {
        var context = CreateServerMapEvent();
        var joinerPartyId = JoinNewServerPartyToSide(context.MapEventId, BattleSideEnum.Attacker);
        WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        var leader = Clients.First();
        SeatPlayerAtMenu(leader, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        var joiner = Clients.Last();
        SeatPlayerAtMenu(joiner, "2", joinerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        const int HostEpoch = 7;
        // A host assignment can remain after everyone left the mission. It must not make the server's own conclusion stale.
        Server.Call(() => Server.Resolve<IBattleHostRegistry>().Set(
            context.MapEventId, new BattleHostAssignment("1", Array.Empty<string>(), HostEpoch)));
        Server.InternalMessages.Clear();

        foreach (var player in new[] { leader, joiner })
        {
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(
                player.NetPeer, new NetworkRequestCaptureEnemy(context.MapEventId)), BattleResultDisabledMethods);
        }

        // The second click finds the battle ended and writes nothing.
        var conclusion = Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Assert.Equal(BattleState.AttackerVictory, conclusion.BattleState);
        Assert.True(conclusion.Applied);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());

        Server.InternalMessages.Clear();
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this, new AuthoritativeBattleConclusionRequested(
            context.MapEventId, BattleState.AttackerVictory, HostEpoch)), BattleResultDisabledMethods);

        // The late report hears that it changed nothing.
        Assert.False(Assert.Single(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>()).Applied);
        AssertWonEverywhere(context.MapEventId, context.AttackerPartyId, BattleSideEnum.Attacker, players: 2);
    }

    /// <summary>
    /// Everyone else can drop out of the mission before the host reports the win. The waiting winner, here a defender who gets
    /// no "Leave...", ends the battle with the button.
    /// </summary>
    [Fact]
    public void WaitingWinner_WhenNobodyIsLeftToReportTheWin_CanCaptureTheEnemy()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.AttackerPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.DefenderPartyId, context.MapEventId, BattleSideEnum.Defender);
        WinMissionAndWaitForServer(client, context.MapEventId, BattleSideEnum.Defender);

        ClickCapture(client);

        AssertWonEverywhere(context.MapEventId, context.DefenderPartyId, BattleSideEnum.Defender);
        AssertLootIsStaged(client);
    }

    private (EnvironmentInstance Client, MapEventContext Context) SeatAttackerAgainstWoundedEnemy()
    {
        var context = CreateServerMapEvent();
        WoundWholeParty(context.DefenderPartyId, WoundedEnemies);
        var client = Clients.First();
        SeatPlayerAtMenu(client, "1", context.AttackerPartyId, context.MapEventId, BattleSideEnum.Attacker);
        return (client, context);
    }

    /// <summary>Seats the player in the battle's encounter menu, with vanilla's capture option.</summary>
    private void SeatPlayerAtMenu(EnvironmentInstance client, string controllerId, string partyId, string mapEventId, BattleSideEnum side)
    {
        SeatPlayer(client, controllerId, partyId, mapEventId, side);
        client.Call(() => AddVanillaMenu(new EncounterGameMenuBehavior(), "encounter", (CaptureOption, "Capture the enemy.", false)),
            MapEventDisabledMethods);
    }

    /// <summary>The harness has no battle reward model, so without this nobody gets the prisoners.</summary>
    private void UseRealBattleRewardModel() => Server.Call(() => AddGameModel(new DefaultBattleRewardModel()));

    /// <summary>Lets the game share out the prisoners. The other loot stays off, because the headless parties have none to roll.</summary>
    private IReadOnlyList<MethodBase> RealCaptureDisabledMethods => BattleResultDisabledMethods
        .Where(method => method.Name != nameof(DefaultBattleRewardModel.GetCaptureMemberChancesForWinnerParties))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyCasualties"))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyItems"))
        .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyPrisoners"))
        .ToList();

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

    private void AssertDenied(EnvironmentInstance client, string mapEventId, BattleConclusionDeniedReason reason, string textId)
    {
        AssertDenialIsShown(client, reason, textId);

        Assert.Empty(Server.InternalMessages.GetMessages<BattleStateChangeProcessed>());
        Server.Call(() => Assert.Equal(
            BattleState.None, Server.GetRegisteredObject<MapEvent>(mapEventId).BattleState), MapEventDisabledMethods);
    }

    private void AssertDenialIsShown(EnvironmentInstance client, BattleConclusionDeniedReason reason, string textId)
    {
        var denied = Assert.Single(Server.NetworkSentMessages.GetMessages<NetworkCaptureEnemyDenied>());
        Assert.Equal(reason, denied.Reason);
        var shown = Assert.Single(client.InternalMessages.GetMessages<ShowLocalizedInformation>());
        Assert.Contains($"{{={textId}}}", shown.Text.Value);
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
