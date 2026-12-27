using System.Reflection;
using Common.Util;
using Coop.Api.Messaging;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.Players;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>The practice battle rules for knockouts, results, morale, defeated parties and simulation, and what the other parts of
/// this class share.</summary>
public partial class PracticeBattleTests : MapEventTestBase
{
    public PracticeBattleTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void FinishedPracticeBattle_ChangesNothingAndStagesBothEncountersToEnd()
    {
        var ctx = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        var winner = Clients.First();
        var loser = Clients.Last();
        PutPlayerInEncounter(winner, "1", ctx.AttackerPartyId, ctx.MapEventId);
        PutPlayerInEncounter(loser, "2", ctx.DefenderPartyId, ctx.MapEventId);
        MarkPracticeBattle(Server, ctx.MapEventId);

        string attackerResultPartyId = null!, defenderResultPartyId = null!;
        PartyRewards attackerBefore = default, defenderBefore = default;
        Server.Call(() =>
        {
            // The victory path asks the encounter model which parties to move; an XP commit would read the others.
            Server.UseModels(new DefaultEncounterModel(), new FixedHitPointsModel(), new FixedHitXpModel(),
                new DefaultPartyTroopUpgradeModel(), new PassThroughTrainingModel());
            var mapEvent = Server.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            var attacker = mapEvent.AttackerSide.Parties[0];
            var defender = mapEvent.DefenderSide.Parties[0];
            var item = Server.GetRegisteredObject<ItemObject>(itemId);
            SeedRewardsOfAnOrdinaryWin(attacker, defender, UpgradeableTroop(troopId), item);

            attackerBefore = PartyRewards.Of(attacker.Party, item);
            defenderBefore = PartyRewards.Of(defender.Party, item);
            Assert.True(Server.ObjectManager.TryGetId(attacker, out attackerResultPartyId));
            Assert.True(Server.ObjectManager.TryGetId(defender, out defenderResultPartyId));
        }, MapEventDisabledMethods);

        winner.Call(() => winner.GetRegisteredObject<MapEvent>(ctx.MapEventId).BattleState = BattleState.AttackerVictory,
            ConcludeVictoryDisabledMethods());

        Server.Call(() =>
        {
            var attacker = Server.GetRegisteredObject<MobileParty>(ctx.AttackerPartyId).Party;
            var defender = Server.GetRegisteredObject<MobileParty>(ctx.DefenderPartyId).Party;
            var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
            var item = Server.GetRegisteredObject<ItemObject>(itemId);
            Assert.Equal(0, attacker.MemberRoster.GetElementXp(attacker.MemberRoster.FindIndexOfTroop(troop)));
            Assert.Equal(attackerBefore, PartyRewards.Of(attacker, item));
            Assert.Equal(defenderBefore, PartyRewards.Of(defender, item));
        });

        AssertOneEmptyResult(winner, ctx.MapEventId, attackerResultPartyId, BattleSideEnum.Attacker);
        AssertOneEmptyResult(loser, ctx.MapEventId, defenderResultPartyId, BattleSideEnum.Defender);
        foreach (var instance in Clients.Prepend(Server))
            instance.Call(() => Assert.False(instance.ObjectManager.TryGetObject<MapEvent>(ctx.MapEventId, out _)));
        // The destroyed-encounter cleanup is suppressed, so each encounter stays at the state that ends it.
        AssertEncounterState(winner, PlayerEncounterState.CaptureHeroes);
        AssertEncounterState(loser, PlayerEncounterState.End);
    }

    // The client's player leads the party and stands in the battle's encounter.
    private void PutPlayerInEncounter(EnvironmentInstance client, string controllerId, string partyId, string mapEventId)
    {
        RegisterAsPlayerParty(controllerId, TestEnvironment.CreateRegisteredObject<Hero>(), partyId);
        Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
        client.Call(() => Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId), MapEventDisabledMethods);
        EnableHeadlessEncounterFinish(client);
        var encounter = SetMockPlayerEncounter(client, mapEventId: mapEventId);
        // The skipped constructor leaves the ship list null; the results callback adds the looted ships to it.
        client.Call(() => encounter._alternativeReceivedLootShips = new List<Ship>());
    }

    // Everything an ordinary win would hand the winner, which a practice win must leave where it is.
    private static void SeedRewardsOfAnOrdinaryWin(MapEventParty winner, MapEventParty loser, CharacterObject troop, ItemObject item)
    {
        winner.Party.MemberRoster.AddToCounts(troop, 2);
        winner.Update();
        loser.Party.MemberRoster.AddToCounts(troop, 2);
        loser.Party.PrisonRoster.AddToCounts(troop, 1);
        loser.Party.ItemRoster.AddToCounts(item, 3);

        // The pending gold, renown, influence and morale.
        winner.PlunderedGold = 500;
        winner.SetRenownInfluenceAndMoraleOnBattleEnd(new ExplainedNumber(10f), new ExplainedNumber(10f), new ExplainedNumber(10f));
        // A knockout, which would earn the troop XP.
        winner.OnTroopScoreHit(winner.Troops.First(element => element.Troop == troop).Descriptor, troop, 30,
            isFatal: true, isTeamKill: false, attackerWeapon: null, isSimulatedHit: false, captain: null);
    }

    [Fact]
    public void DefeatedSideOfPracticeBattle_LosesNoMorale()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);

        Server.Call(() =>
        {
            Server.UseModels(new DefaultPartyMoraleModel());
            float DefeatMoraleChange(string mapEventId)
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var defender = mapEvent.DefenderSide.LeaderParty.MobileParty;
                var before = defender.RecentEventsMorale;
                mapEvent._battleState = BattleState.AttackerVictory;
                mapEvent.ApplyMoraleAndBehaviorUpdatesOfDefeatedParties();
                return defender.RecentEventsMorale - before;
            }

            Assert.Equal(-20f, DefeatMoraleChange(ordinary.MapEventId));
            Assert.Equal(0f, DefeatMoraleChange(practice.MapEventId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void PracticeBattle_LeavesNeitherSideDisorganized_WhileAnOrdinaryBattleDoes()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        // Only a party of ten or more is slowed, and only when a side's healthy count differs from its count at the start.
        foreach (var partyId in new[] { ordinary.AttackerPartyId, ordinary.DefenderPartyId, practice.AttackerPartyId, practice.DefenderPartyId })
            SeedPartyTroopOnAll(partyId, troopId, 10);

        Server.Call(() =>
        {
            Server.UseModels(new DefaultPartyImpairmentModel());
            var disorganizing = ObjectHelper.SkipConstructor<DisorganizedStateCampaignBehavior>();
            (bool Attacker, bool Defender) DisorganizedAfter(MapEventContext battle)
            {
                disorganizing.OnMapEventEnd(Server.GetRegisteredObject<MapEvent>(battle.MapEventId));
                return (Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).IsDisorganized,
                    Server.GetRegisteredObject<MobileParty>(battle.DefenderPartyId).IsDisorganized);
            }

            Assert.Equal((true, true), DisorganizedAfter(ordinary));
            Assert.Equal((false, false), DisorganizedAfter(practice));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void DefeatedAiPartyWithWoundedTroops_InPracticeBattle_IsKept()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        MarkPracticeBattle(Server, practice.MapEventId);

        // Records the party's destruction without running it; vanilla turns a leader fugitive only in that same branch.
        using var destruction = new MethodCallRecorder(Priority.Last,
            AccessTools.Method(typeof(DestroyPartyAction), nameof(DestroyPartyAction.Apply)));

        Server.Call(() =>
        {
            // The defender keeps only knocked-out troops, as after losing, and the patched end of battle runs for it.
            string[] EndBattleForDefeatedDefender(string mapEventId)
            {
                destruction.Clear();
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var defender = mapEvent.DefenderSide.LeaderParty;
                defender.MemberRoster.Clear();
                defender.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 2, woundedCount: 2);
                Assert.Equal(0, defender.NumberOfHealthyMembers);
                mapEvent._battleState = BattleState.AttackerVictory;

                mapEvent.DefenderSide.HandleMapEventEndForPartyInternal(defender);

                Assert.Null(defender.MapEventSide);
                Assert.True(defender.IsActive);
                Assert.True(Server.ObjectManager.TryGetId(defender.MobileParty, out _));
                Assert.Equal(2, defender.MemberRoster.TotalWounded);
                return destruction.CallsFor(Server);
            }

            Assert.Equal(new[] { nameof(DestroyPartyAction.Apply) }, EndBattleForDefeatedDefender(ordinary.MapEventId));
            Assert.Empty(EndBattleForDefeatedDefender(practice.MapEventId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void ResultsOfPracticeBattle_CommitNothing_WhileAnOrdinaryBattleCommitsAll()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);
        // Records the commit without running it; it needs a live campaign world.
        using var commits = new MethodCallRecorder(Priority.Last,
            AccessTools.Method(typeof(MapEventResultsInterface), nameof(MapEventResultsInterface.CalculateAndCommitMapEventResults)));

        int CommitsOf(MapEventContext battle)
        {
            commits.Clear();
            Server.Call(() => Server.Resolve<IMessageBroker>().Publish(this,
                new CommitMapEventResults(Server.GetRegisteredObject<MapEvent>(battle.MapEventId))), MapEventDisabledMethods);
            Server.PumpGameThread();
            return commits.CountFor(Server);
        }

        Assert.Equal(1, CommitsOf(ordinary));
        Assert.Equal(0, CommitsOf(practice));
    }

    private MapEventContext CreateBattleOfConnectedPlayer(EnvironmentInstance client, string controllerId)
    {
        var (_, partyId) = CreatePlayerHeroParty(controllerId);
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);
        return CreateServerMapEvent(attackerId: partyId);
    }

    private static Agent SpawnTroop(MockMission mission, CharacterObject troop)
    {
        var agent = mission.SpawnAgent(new AgentBuildData(troop).Controller(AgentControllerType.AI));
        // Patched code runs as Harmony's replacement, which can inline Agent getters past the fixture shims, so the agent's
        // own fields carry its character and flags, and an empty component list stands for no owner party.
        Assert.True(AgentMirror.TryGet(agent, out var mirror));
        NativeAgentFields.Back(agent, mirror);
        AccessTools.Field(typeof(Agent), "_components").SetValue(agent, new TaleWorlds.Library.MBList<AgentComponent>());
        return agent;
    }

    [Fact]
    public void SimulationRequest_FromPracticeBattleParticipant_IsRejectedBeforeAnyClaim()
    {
        var practiceRequester = Clients.First();
        var ordinaryRequester = Clients.Last();
        var practice = CreateServerMapEvent();
        var ordinary = CreateServerMapEvent();
        foreach (var (client, controllerId, battle) in new[] { (practiceRequester, "1", practice), (ordinaryRequester, "2", ordinary) })
        {
            RegisterAsPlayerParty(controllerId, TestEnvironment.CreateRegisteredObject<Hero>(), battle.AttackerPartyId);
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
        }
        MarkPracticeBattle(Server, practice.MapEventId);
        Server.NetworkSentMessages.Clear();

        var requestId = Guid.NewGuid().ToString();
        Server.Call(() => Server.Resolve<IMessageBroker>().Publish(practiceRequester.NetPeer, new NetworkBattleStartRequest(
            requestId, (int)BattleStartMode.Simulation, practice.MapEventId, practice.AttackerPartyId)),
            MapEventDisabledMethods);

        // The requester is reset to no claim and refused; nobody opens a simulation and the server holds no claim.
        var received = practiceRequester.InternalMessages;
        Assert.Single(received.GetMessages<NetworkBattleSimulationCancelled>(), message => message.MapEventId == practice.MapEventId);
        Assert.Equal((int)BattleStartMode.Unclaimed,
            Assert.Single(received.GetMessages<NetworkBattleModeSet>(), message => message.MapEventId == practice.MapEventId).Mode);
        Assert.False(Assert.Single(received.GetMessages<NetworkBattleStartReply>(), reply => reply.RequestId == requestId).Accepted);
        Assert.Empty(Server.NetworkSentMessages.GetMessages<NetworkOpenBattleSimulation>());
        Assert.False(ServerBattleModeArbiter.IsClaimed(practice.MapEventId));

        // The same request from a participant of an ordinary battle is accepted.
        Server.Call(() => StartAcceptedSimulation(ordinaryRequester, ordinary));
        Server.Call(() => ServerBattleModeArbiter.Release(ordinary.MapEventId));
    }

    // An upgradeable troop on the server, so the party can keep the XP it gains.
    private CharacterObject UpgradeableTroop(string troopId)
    {
        var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
        var target = GameObjectCreator.CreateInitializedObject<CharacterObject>();
        troop.Level = 6;
        target.Level = 11;
        troop.UpgradeTargets = new[] { target };
        return troop;
    }

    private IReadOnlyList<MethodBase> ConcludeVictoryDisabledMethods() => BattleResultDisabledMethods
        .Append(AccessTools.Method(typeof(MapEvent), "CaptureDefeatedPartyMembers"))
        .Append(AccessTools.Method(typeof(GameMenu), nameof(GameMenu.ExitToLast)))
        .Append(AccessTools.Method(typeof(MapEventRegistry), "CloseDestroyedMapEventEncounterIfNeeded"))
        .ToList();

    // The player's one result names its own party and side, and carries no loot.
    private static void AssertOneEmptyResult(EnvironmentInstance client, string mapEventId, string resultPartyId, BattleSideEnum side)
    {
        var result = Assert.Single(client.InternalMessages.GetMessages<NetworkCommitMapEventResults>(),
            message => message.MapEventId == mapEventId);
        Assert.Equal(resultPartyId, result.PlayerMapEventPartyId);
        Assert.Equal(side, result.PlayerSide);
        Assert.Equal(BattleSideEnum.Attacker, result.WinningSide);
        Assert.True(result.PlayerLootData.LootedItems is null or { Count: 0 });
        Assert.True(result.PlayerLootData.LootedMembers is null or { Count: 0 });
        Assert.True(result.PlayerLootData.LootedPrisoners is null or { Count: 0 });
        Assert.True(result.PlayerLootData.LootedShips is null or { Count: 0 });
    }

    // The encounter reached the state that ends it and took in empty loot of each kind, ships included.
    private static void AssertEncounterState(EnvironmentInstance client, PlayerEncounterState expected)
    {
        client.Call(() =>
        {
            var encounter = PlayerEncounter.Current;
            Assert.NotNull(encounter);
            Assert.Equal(expected, encounter.EncounterState);
            Assert.Equal(0, encounter.RosterToReceiveLootItems.Count);
            Assert.Equal(0, encounter.RosterToReceiveLootMembers.TotalManCount);
            Assert.Equal(0, encounter.RosterToReceiveLootPrisoners.TotalManCount);
            Assert.Empty(encounter.ReceivedLootShips);
        });
    }

    /// <summary>What a party and its leader could gain or lose in a battle.</summary>
    private readonly record struct PartyRewards(int Gold, float Renown, float Influence, float Morale, int Items, int Prisoners, int Members)
    {
        public static PartyRewards Of(PartyBase party, ItemObject item) => new(
            party.LeaderHero.Gold,
            party.LeaderHero.Clan.Renown,
            party.LeaderHero.Clan.Influence,
            party.MobileParty.RecentEventsMorale,
            party.ItemRoster.GetItemNumber(item),
            party.PrisonRoster.TotalManCount,
            party.MemberRoster.TotalManCount);
    }

    /// <summary>The default stats model reads perks for hit points; a fixed value keeps perks out of these tests.</summary>
    private sealed class FixedHitPointsModel : DefaultCharacterStatsModel
    {
        public override ExplainedNumber MaxHitpoints(CharacterObject character, bool includeDescriptions = false) => new(100f);
    }

    /// <summary>Commits each troop's battle XP as is, without the perk bonuses or shared XP the default model adds.</summary>
    private sealed class PassThroughTrainingModel : DefaultPartyTrainingModel
    {
        public override ExplainedNumber CalculateXpGainFromBattles(FlattenedTroopRosterElement troopRosterElement, PartyBase party)
            => new(troopRosterElement.XpGained);

        public override int GenerateSharedXp(CharacterObject troop, int xp, MobileParty mobileParty) => 0;
    }
}
