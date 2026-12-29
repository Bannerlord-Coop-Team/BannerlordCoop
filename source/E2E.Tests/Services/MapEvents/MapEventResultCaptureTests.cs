using System.Collections.Generic;
using System.Linq;
using E2E.Tests.Util;
using GameInterface.Services.MapEvents.Interfaces;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.SaveSystem;
using TaleWorlds.SaveSystem.Definition;
using TaleWorlds.SaveSystem.Load;
using TaleWorlds.SaveSystem.Save;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

public class MapEventResultCaptureTests : MapEventTestBase
{
    public MapEventResultCaptureTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void LootingAHeldLord_PlayerDoesNotAnswer_BattleResultsEndCaptivityBeforeSave()
    {
        var (_, winnerPartyId) = CreatePlayerHeroParty("1");
        var context = CreateServerMapEvent(attackerId: winnerPartyId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var lordId = TestEnvironment.CreateRegisteredObject<Hero>();

        using var nativeState = new NativeHeroStateScope();
        Server.Call(() =>
        {
            Campaign.Current._gameModels = new GameModels(new List<GameModel>
            {
                new DefaultBattleRewardModel(),
                new DefaultCharacterStatsModel(),
            });
            var battle = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
            var winner = Server.GetRegisteredObject<MobileParty>(winnerPartyId);
            var defeatedCaptor = Server.GetRegisteredObject<MobileParty>(context.DefenderPartyId);
            var lord = Server.GetRegisteredObject<Hero>(lordId);
            lord.Occupation = Occupation.Lord;
            winner.MemberRoster.AddToCounts(Server.GetRegisteredObject<CharacterObject>(troopId), 1);
            TakePrisonerAction.Apply(defeatedCaptor.Party, lord);
            Assert.Same(defeatedCaptor.Party, lord.PartyBelongedToAsPrisoner);
            Assert.True(lord.IsPrisoner);
            battle._battleState = BattleState.AttackerVictory;

            var winnerBattleParty = Assert.Single(battle.AttackerSide.Parties);
            Assert.NotNull(winnerBattleParty.RosterToReceiveLootMembers);
            var captive = Assert.Single(defeatedCaptor.PrisonRoster.GetTroopRoster());
            var lootChances = Campaign.Current.Models.BattleRewardModel
                .GetLootPrisonerChances(battle.AttackerSide.Parties, captive);
            Assert.Same(winnerBattleParty, Assert.Single(lootChances).Key);
            var playerLoot = new Dictionary<MapEventParty, TroopRoster>
            {
                [winnerBattleParty] = TroopRoster.CreateDummyTroopRoster(),
            };

            var results = (MapEventResultsInterface)Server.Resolve<IMapEventResultsInterface>();
            results.LootDefeatedPartyPrisoners(battle.AttackerSide.Parties, battle.DefenderSide.Parties, playerLoot);
            Assert.False(defeatedCaptor.PrisonRoster.Contains(lord.CharacterObject));
            Assert.False(playerLoot[winnerBattleParty].Contains(lord.CharacterObject));

            // Save before a campaign tick can repair captivity.
            var definitions = new DefinitionContext();
            definitions.FillWithCurrentTypes();
            Assert.False(definitions.GotError, string.Join("\n", definitions.Errors));
            var metadata = new MetaData();
            var save = new SaveContext(definitions);
            Assert.True(save.Save(lord, metadata, out var error), error);
            var driver = new InMemDriver();
            Assert.Equal(SaveResult.Success,
                driver.Save("looted_lord", 1, metadata, save.SaveData).GetAwaiter().GetResult().SaveResult);
            var load = new LoadContext(definitions, driver);
            Assert.True(load.Load(driver.Load("looted_lord"), loadAsLateInitialize: true));
            var loadedLord = Assert.IsType<Hero>(load.RootObject);
            Assert.False(loadedLord.IsPrisoner);
            Assert.Null(loadedLord.PartyBelongedToAsPrisoner);
        });
    }

    [Fact]
    public void CalculateAndCommitMapEventResults_NoCaptorAvailable_CompletesWithoutPrisoner()
    {
        var context = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        var disabledMethods = MapEventDisabledMethods
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyCasualties"))
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyItems"))
            .Append(AccessTools.Method(typeof(MapEventResultsInterface), "LootDefeatedPartyPrisoners"))
            .Append(AccessTools.Method(typeof(MapEvent), "LootDefeatedPartyShips"))
            .Append(AccessTools.Method(typeof(MapEvent), "CommitCalculatedMapEventResults"))
            .Append(AccessTools.Method(typeof(MapEvent), "FindWinnerPartyToGetCurrentLootObjectBasedOnChances"))
            .ToList();

        Server.Call(() =>
        {
            Campaign.Current._gameModels = new GameModels(
                new List<GameModel> { new DefaultBattleRewardModel() });

            Assert.True(Server.ObjectManager.TryGetObject<MapEvent>(context.MapEventId, out var mapEvent));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(context.AttackerPartyId, out var attacker));
            Assert.True(Server.ObjectManager.TryGetObject<MobileParty>(context.DefenderPartyId, out var defender));
            Assert.True(Server.ObjectManager.TryGetObject<CharacterObject>(troopId, out var troop));

            attacker.Party.MemberRoster = new TroopRoster(attacker.Party);
            defender.Party.MemberRoster = new TroopRoster(defender.Party);
            attacker.MemberRoster.AddToCounts(troop, 1);
            defender.MemberRoster.AddToCounts(troop, 1);
            mapEvent._battleState = BattleState.AttackerVictory;

            Server.Resolve<IMapEventResultsInterface>()
                .CalculateAndCommitMapEventResults(mapEvent, out var playerLootData);

            Assert.True(mapEvent._mapEventResultsApplied);
            Assert.Equal(0, defender.MemberRoster.TotalManCount);
            Assert.Equal(0, attacker.PrisonRoster.TotalManCount);
            Assert.Empty(playerLootData.LootedPrisoners);
        }, disabledMethods);
    }
}
