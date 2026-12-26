using Common.Util;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.CampaignService.Statistics.Data;
using GameInterface.Services.CampaignService.Statistics.Interfaces;
using GameInterface.Services.CampaignService.Statistics.Messages;
using GameInterface.Services.Incidents.Interfaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;

namespace E2E.Tests.Services.MapEvents;

/// <summary>No rewards: a practice win counts in no statistics and gives no renown, relations or incidents.</summary>
public partial class PracticeBattleTests
{
    [Fact]
    public void PracticeBattle_CountsAsNoWinOrLossInPlayerStatistics()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkPracticeBattle(Server, practice.MapEventId);

        Server.Call(() =>
        {
            var players = Server.Resolve<IPlayerManager>();
            var playerStatistics = Server.Resolve<ICoopSessionProvider>().CoopSession.StatisticsPlayerData.PlayerStatistics;
            StatisticsData PlayerLeading(PartyBase party)
            {
                Assert.True(Server.ObjectManager.TryGetId(party.LeaderHero, out var heroId));
                Assert.True(players.AddPlayer(new Player(heroId, heroId, string.Empty, string.Empty, string.Empty)));
                return playerStatistics[heroId] = new StatisticsData();
            }
            (StatisticsData Winner, StatisticsData Loser) EndBattle(string mapEventId)
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var statistics = (PlayerLeading(mapEvent.AttackerSide.LeaderParty), PlayerLeading(mapEvent.DefenderSide.LeaderParty));
                mapEvent._battleState = BattleState.AttackerVictory;
                ObjectHelper.SkipConstructor<StatisticsCampaignBehavior>().OnMapEventEnd(mapEvent);
                return statistics;
            }

            var (ordinaryWinner, ordinaryLoser) = EndBattle(ordinary.MapEventId);
            Assert.Equal(1, ordinaryWinner.NumberOfBattlesWon);
            Assert.Equal(1, ordinaryLoser.NumberOfBattlesLost);

            var (practiceWinner, practiceLoser) = EndBattle(practice.MapEventId);
            Assert.Equal(0, practiceWinner.NumberOfBattlesWon);
            Assert.Equal(0, practiceLoser.NumberOfBattlesLost);
        });
    }

    [Fact]
    public void KnockoutsInPracticeMission_AreNotSentToThePlayerStatistics()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        var heroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var client = Clients.First();
        MarkPracticeBattle(client, practice.MapEventId);
        using var fixture = new MissionEngineFixture();

        // The player knocks out one troop in the battle's mission, which then ends and sends its counts.
        int[] KnockoutsSentAfter(MapEventContext battle)
        {
            EnterMission(client, battle.MapEventId);
            client.NetworkSentMessages.Clear();
            client.Call(() =>
            {
                Game.Current.PlayerTroop = client.GetRegisteredObject<Hero>(heroId).CharacterObject;
                var troop = client.GetRegisteredObject<CharacterObject>(troopId);
                var mission = fixture.CreateMission(client);
                mission.MainAgent = SpawnTroop(mission, troop);
                ObjectHelper.SkipConstructor<StatisticsCampaignBehavior>().OnAgentRemoved(SpawnTroop(mission, troop), mission.MainAgent);
                client.Resolve<IStatisticsCampaignBehaviorInterface>().SendMissionStatistics();
            }, MapEventDisabledMethods);
            return client.NetworkSentMessages.GetMessages<NetworkMissionStatistics>().Select(message => message.TroopsKnockedOrKilledByPlayer).ToArray();
        }

        // Without any count to report, nothing is sent at all. The ordinary battle comes second, so it must replace the practice one.
        Assert.Empty(KnockoutsSentAfter(practice));
        Assert.Equal(new[] { 1 }, KnockoutsSentAfter(ordinary));
    }

    [Fact]
    public void ScoreboardOfPracticeBattle_ShowsNoRewards_LiveOrCached()
    {
        var ctx = CreateServerMapEvent();
        var outsiderId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        // Only a side with troops earns a share of the loot.
        SeedPartyTroopOnAll(ctx.AttackerPartyId, TestEnvironment.CreateRegisteredObject<CharacterObject>(), 3);
        var encounter = SetMockPlayerEncounter(Server, mapEventId: ctx.MapEventId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            var winner = mapEvent.AttackerSide.Parties[0];
            winner.SetRenownInfluenceAndMoraleOnBattleEnd(new ExplainedNumber(10f), new ExplainedNumber(10f), new ExplainedNumber(10f));
            Server.Resolve<IMainPartyBattleRewardsCache>().Capture(mapEvent, winner, 0.5f);
            // Live from the main party's place in the battle, or cached once the main party is on neither side.
            (float Renown, float Influence, float Morale, float LootRate) Shown(string mainPartyId)
            {
                Campaign.Current.MainParty = Server.GetRegisteredObject<MobileParty>(mainPartyId);
                encounter.GetBattleRewards(out var renown, out var influence, out var morale, out var lootRate, out _);
                return (renown.ResultNumber, influence.ResultNumber, morale.ResultNumber, lootRate);
            }

            Assert.Equal((10f, 10f, 10f, 1f), Shown(ctx.AttackerPartyId));
            Assert.Equal((10f, 10f, 10f, 0.5f), Shown(outsiderId));

            Server.Resolve<IPracticeBattleRegistry>().Mark(mapEvent);

            Assert.Equal((0f, 0f, 0f, 0f), Shown(ctx.AttackerPartyId));
            Assert.Equal((0f, 0f, 0f, 0f), Shown(outsiderId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void PracticeWin_GivesNoRelationOrIncidentRewards_WhileAnOrdinaryWinDoes()
    {
        var ordinary = CreateBattleOfConnectedPlayer(Clients.First(), "OrdinaryWinner");
        var practice = CreateBattleOfConnectedPlayer(Clients.Last(), "PracticeWinner");
        var ordinaryLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        var practiceLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        MarkPracticeBattle(Server, practice.MapEventId);
        const string warlordId = "PracticeTestWarlordPerk";
        foreach (var instance in Clients.Append(Server))
            instance.Call(() => Assert.True(instance.ObjectManager.AddExisting(warlordId, DefaultPerks.Charm.Warlord)));
        // Records each reward without running it: the relation change, and a won battle's log and incident roll.
        // ApplyRelationChangeBetweenHeroes is a one-line wrapper the JIT can inline past a patch, so its ApplyInternal is recorded.
        using var rewards = new MethodCallRecorder(Priority.Last,
            AccessTools.Method(typeof(ChangeRelationAction), nameof(ChangeRelationAction.ApplyInternal)),
            AccessTools.Method(typeof(IncidentsCampaignBehaviourInterface), "CreateBattleLog"),
            AccessTools.Method(typeof(IncidentsCampaignBehaviourInterface), nameof(IncidentsCampaignBehaviourInterface.TryInvokeIncident)));

        Server.Call(() =>
        {
            var incidentModel = new AlwaysRollIncidentModel();
            Server.UseModels(incidentModel);
            var relations = ObjectHelper.SkipConstructor<CharacterRelationCampaignBehavior>();
            var incidents = Server.Resolve<IIncidentsCampaignBehaviourInterface>();
            // The winner has Warlord and one more lord in its clan, and beats a lord party, so Warlord picks that lord.
            (string[] Calls, int Rolls) WinAsWarlord(string mapEventId, string lordId)
            {
                rewards.Clear();
                var rollsBefore = incidentModel.Rolls;
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var winnerLeader = mapEvent.AttackerSide.LeaderParty.LeaderHero;
                winnerLeader.SetPerkValueInternal(DefaultPerks.Charm.Warlord, true);
                Server.GetRegisteredObject<Hero>(lordId).Clan = winnerLeader.Clan;
                mapEvent._battleState = BattleState.AttackerVictory;

                relations.OnMapEventEnded(mapEvent);
                incidents.OnMapEventEnded(mapEvent);
                return (rewards.CallsFor(Server), incidentModel.Rolls - rollsBefore);
            }

            var (ordinaryCalls, ordinaryRolls) = WinAsWarlord(ordinary.MapEventId, ordinaryLordId);
            Assert.Equal(new[]
            {
                nameof(ChangeRelationAction.ApplyInternal),
                "CreateBattleLog",
                nameof(IncidentsCampaignBehaviourInterface.TryInvokeIncident),
            }, ordinaryCalls);
            Assert.Equal(1, ordinaryRolls);
            var (practiceCalls, practiceRolls) = WinAsWarlord(practice.MapEventId, practiceLordId);
            Assert.Empty(practiceCalls);
            Assert.Equal(0, practiceRolls);
        }, MapEventDisabledMethods);
    }

    /// <summary>Counts each incident roll it is asked for, and lets every one through: the chance is above any roll.</summary>
    private sealed class AlwaysRollIncidentModel : DefaultIncidentModel
    {
        public int Rolls { get; private set; }

        public override float GetIncidentTriggerGlobalProbability()
        {
            Rolls++;
            return 2f;
        }
    }
}
