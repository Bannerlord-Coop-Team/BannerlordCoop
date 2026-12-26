using System.Reflection;
using Common.Util;
using Coop.Api.Messaging;
using Coop.Core.Server.Connections.Messages;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Environment.MockEngine;
using E2E.Tests.Util;
using GameInterface.CoopSessionData;
using GameInterface.Services.CampaignService.Statistics.Data;
using GameInterface.Services.CampaignService.Statistics.Interfaces;
using GameInterface.Services.CampaignService.Statistics.Messages;
using GameInterface.Services.Equipments.Messages;
using GameInterface.Services.Heroes.Data;
using GameInterface.Services.Incidents.Interfaces;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Handlers;
using GameInterface.Services.MapEvents.Interfaces;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Services.MapEvents.Patches;
using GameInterface.Services.Players;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using SandBox.CampaignBehaviors;
using SandBox.GameComponents;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.CharacterDevelopment;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.GameMenus;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Naval;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>The practice battle rules for knockouts, results, XP, horses, morale, statistics, marriage offers, defeated parties,
/// rejoining, war, and simulation.</summary>
public class PracticeBattleTests : MapEventTestBase
{
    public PracticeBattleTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void FinishedPracticeBattle_ChangesNothingAndStagesBothEncountersToEnd()
    {
        var ctx = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var itemId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.AttackerPartyId);
        RegisterAsPlayerParty("2", TestEnvironment.CreateRegisteredObject<Hero>(), ctx.DefenderPartyId);
        var winner = Clients.First();
        var loser = Clients.Last();
        foreach (var (client, controllerId, partyId) in new[] { (winner, "1", ctx.AttackerPartyId), (loser, "2", ctx.DefenderPartyId) })
        {
            Server.Resolve<IPlayerManager>().BindRegisteredPeer(controllerId, client.NetPeer);
            client.Call(() => Campaign.Current.MainParty = client.GetRegisteredObject<MobileParty>(partyId), MapEventDisabledMethods);
            EnableHeadlessEncounterFinish(client);
            var encounter = SetMockPlayerEncounter(client, mapEventId: ctx.MapEventId);
            // The skipped constructor leaves the ship list null; the results callback adds the looted ships to it.
            client.Call(() => encounter._alternativeReceivedLootShips = new List<Ship>());
        }
        MarkOnServer(ctx.MapEventId);

        string attackerResultPartyId = null!, defenderResultPartyId = null!;
        PartyRewards attackerBefore = default, defenderBefore = default;
        Server.Call(() =>
        {
            // The victory path asks the encounter model which parties to move; an XP commit would read the others.
            UseModels(Server, new DefaultEncounterModel(), new FixedHitPointsModel(), new FixedHitXpModel(),
                new DefaultPartyTroopUpgradeModel(), new PassThroughTrainingModel());
            var mapEvent = Server.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            var attacker = mapEvent.AttackerSide.Parties[0];
            var defender = mapEvent.DefenderSide.Parties[0];
            var troop = UpgradeableTroop(troopId);
            var item = Server.GetRegisteredObject<ItemObject>(itemId);
            attacker.Party.MemberRoster.AddToCounts(troop, 2);
            attacker.Update();
            defender.Party.MemberRoster.AddToCounts(troop, 2);
            defender.Party.PrisonRoster.AddToCounts(troop, 1);
            defender.Party.ItemRoster.AddToCounts(item, 3);

            // The winner's pending gold, renown, influence and morale, which a practice win must leave uncommitted.
            attacker.PlunderedGold = 500;
            attacker.SetRenownInfluenceAndMoraleOnBattleEnd(new ExplainedNumber(10f), new ExplainedNumber(10f), new ExplainedNumber(10f));
            // A knockout, which would earn the winner's troop XP in an ordinary battle.
            attacker.OnTroopScoreHit(attacker.Troops.First(element => element.Troop == troop).Descriptor, troop, 30,
                isFatal: true, isTeamKill: false, attackerWeapon: null, isSimulatedHit: false, captain: null);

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

    [Fact]
    public void DefeatedSideOfPracticeBattle_LosesNoMorale()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);

        Server.Call(() =>
        {
            UseModels(Server, new DefaultPartyMoraleModel());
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
        MarkOnServer(practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        // Only a party of ten or more is slowed, and only when a side's healthy count differs from its count at the start.
        foreach (var partyId in new[] { ordinary.AttackerPartyId, ordinary.DefenderPartyId, practice.AttackerPartyId, practice.DefenderPartyId })
            SeedPartyTroopOnAll(partyId, troopId, 10);

        Server.Call(() =>
        {
            UseModels(Server, new DefaultPartyImpairmentModel());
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
    public void PracticeBattle_CountsAsNoWinOrLossInPlayerStatistics()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);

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
        client.Call(() => client.Resolve<IPracticeBattleRegistry>().Mark(client.GetRegisteredObject<MapEvent>(practice.MapEventId)));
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
    public void KnockoutsInPracticeBattle_AreNoCasualtiesOfAWarThatStartedMeanwhile()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);

        int WarCasualtiesAfter(MapEventContext battle)
        {
            var casualties = 0;
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
                var attackers = mapEvent.AttackerSide.LeaderParty.MapFaction;
                var defenders = mapEvent.DefenderSide.LeaderParty.MapFaction;
                mapEvent.AttackerSide.TroopCasualties = 3;
                FactionManager.DeclareWar(attackers, defenders);

                ObjectHelper.SkipConstructor<CampaignWarManagerBehavior>().MapEventEnded(mapEvent);

                var war = attackers.GetStanceWith(defenders);
                casualties = war.TroopCasualties1 + war.TroopCasualties2;
            }, MapEventDisabledMethods);
            return casualties;
        }

        Assert.Equal(3, WarCasualtiesAfter(ordinary));
        Assert.Equal(0, WarCasualtiesAfter(practice));
    }

    [Fact]
    public void DefeatedAiPartyWithWoundedTroops_InPracticeBattle_IsKept()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        MarkOnServer(practice.MapEventId);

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
        MarkOnServer(practice.MapEventId);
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

    [Fact]
    public void HitInPracticeBattle_EarnsNoTroopXpOrContribution_WhileInAnOrdinaryBattleItDoes()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();

        (int TroopXp, int Contribution) EarnedBy(MapEventContext battle)
        {
            (int, int) earned = default;
            Server.Call(() =>
            {
                UseModels(Server, new FixedHitXpModel());
                var troop = Server.GetRegisteredObject<CharacterObject>(troopId);
                var attacker = Server.GetRegisteredObject<MapEvent>(battle.MapEventId).AttackerSide.Parties[0];
                attacker.Party.MemberRoster.AddToCounts(troop, 1);
                attacker.Update();
                var descriptor = attacker.Troops.First(element => element.Troop == troop).Descriptor;
                var contributionBefore = attacker.ContributionToBattle;

                attacker.OnTroopScoreHit(descriptor, troop, 30,
                    isFatal: true, isTeamKill: false, attackerWeapon: null, isSimulatedHit: false, captain: null);

                earned = (attacker.Troops[descriptor].XpGained, attacker.ContributionToBattle - contributionBefore);
            }, MapEventDisabledMethods);
            return earned;
        }

        Assert.Equal((40, 40), EarnedBy(ordinary));
        Assert.Equal((0, 0), EarnedBy(practice));
    }

    [Fact]
    public void HitsAndSurgeryInPracticeBattle_TeachNothing_WhileInAnOrdinaryBattleTheyDo()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        using var lessons = new MethodCallRecorder(
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnCombatHit)),
            AccessTools.Method(typeof(SkillLevelingManager), nameof(SkillLevelingManager.OnSurgeryApplied)));

        string[] LessonsFrom(MapEventContext battle)
        {
            lessons.Clear();
            Server.Call(() =>
            {
                Assert.True(Server.ObjectManager.TryGetId(Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).Party, out var partyBaseId));
                var peer = Clients.First().NetPeer;
                Server.SimulateMessage(peer, new NetworkBattleHitReward(battle.MapEventId, troopId, troopId, captainId: null, heroId: null,
                    BattleSideEnum.Defender, BattleSideEnum.Attacker, isAgentMounted: false, lastSpeedBonus: 0f, lastShotDifficulty: 0f,
                    isSiegeEngineHit: false, lastAttackerWeapon: null, AgentAttackType.Standard, hitpointRatio: 0.5f, damageAmount: 20f,
                    partyBaseId, isSneakAttack: false, affectedAgentHealth: 0f, isAffectorUnderCommand: false));
                Server.SimulateMessage(peer, new NetworkBattleSurgeryReward(battle.AttackerPartyId, battle.MapEventId, true, 3));
            });
            Server.PumpGameThread();
            return lessons.CallsFor(Server);
        }

        Assert.Equal(new[] { nameof(SkillLevelingManager.OnCombatHit), nameof(SkillLevelingManager.OnSurgeryApplied) }, LessonsFrom(ordinary));
        Assert.Empty(LessonsFrom(practice));
    }

    [Fact]
    public void EndOfPracticeBattle_GivesNoPerkXpOrHealingAndUpgradesNobody()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var recovery = AccessTools.Method(typeof(CampaignBattleRecoveryBehavior), nameof(CampaignBattleRecoveryBehavior.CheckRecoveryForMapEventSide));
        var upgrade = AccessTools.Method(typeof(PartyUpgraderCampaignBehavior), nameof(PartyUpgraderCampaignBehavior.UpgradeReadyTroops));
        using var calls = new MethodCallRecorder(Priority.First, recovery, upgrade);
        // Recorded last, so only healing that the practice rule lets through counts.
        using var healing = new MethodCallRecorder(Priority.Last,
            AccessTools.Method(typeof(PartyHealCampaignBehavior), nameof(PartyHealCampaignBehavior.OnBattleEndCheckPerkEffects)));

        string[] CallsAfter(MapEventContext battle)
        {
            calls.Clear();
            healing.Clear();
            Server.Call(() =>
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(battle.MapEventId);
                ObjectHelper.SkipConstructor<PartyHealCampaignBehavior>().OnBattleEndCheckPerkEffects(mapEvent);
                ObjectHelper.SkipConstructor<CampaignBattleRecoveryBehavior>().OnMapEventEnded(mapEvent);
                ObjectHelper.SkipConstructor<PartyUpgraderCampaignBehavior>().MapEventEnded(mapEvent);
            }, MapEventDisabledMethods);
            return calls.CallsFor(Server);
        }

        Assert.Equal(new[] { recovery.Name, recovery.Name, upgrade.Name, upgrade.Name }, CallsAfter(ordinary));
        Assert.Equal(1, healing.CountFor(Server));
        Assert.Empty(CallsAfter(practice));
        Assert.Equal(0, healing.CountFor(Server));
    }

    [Fact]
    public void HorseReportedLostInPracticeBattle_IsKeptOnTheServer_WhileAnOrdinaryBattleTakesIt()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var horseId = TestEnvironment.CreateRegisteredObject<ItemObject>();

        bool KeepsHorse(EnvironmentInstance client, string controllerId, MapEventContext battle)
        {
            string? heroId = null;
            Server.Call(() =>
            {
                var hero = Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).LeaderHero;
                Assert.True(Server.ObjectManager.TryGetId(hero, out heroId));
                Assert.Same(Server.GetRegisteredObject<MapEvent>(battle.MapEventId), hero.PartyBelongedTo.MapEvent);
                hero.BattleEquipment[EquipmentIndex.Horse] = new EquipmentElement(Server.GetRegisteredObject<ItemObject>(horseId));
            });
            RegisterAsPlayerParty(controllerId, heroId!, battle.AttackerPartyId);
            TestEnvironment.ConnectRegisteredPlayer(client, controllerId);

            client.Call(() => client.Resolve<IMessageBroker>().Publish(this,
                new MainHeroMountKilled(client.GetRegisteredObject<Hero>(heroId!), usesCivilianEquipment: false, MountLoss.Lost)));

            var kept = false;
            Server.Call(() => kept = Server.GetRegisteredObject<Hero>(heroId!).BattleEquipment[EquipmentIndex.Horse].Item != null);
            return kept;
        }

        Assert.False(KeepsHorse(Clients.First(), "ordinary-rider", ordinary));
        Assert.True(KeepsHorse(Clients.Last(), "practice-rider", practice));
    }

    [Fact]
    public void OpenMarriageOffer_StaysThroughAPracticeBattle_WhileAnOrdinaryBattleCancelsIt()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherSpouseId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var marriages = ObjectHelper.SkipConstructor<MarriageOfferCampaignBehavior>();

            // One spouse of the offer is in the battle, from the player's clan or from the other one, as a battle starts.
            bool KeepsOffer(bool playerClanSpouseFights, MapEventContext battle, MapEventContext startingBattle)
            {
                var offer = OpenMarriageOffer(playerHeroId, playerClanSpouseFights, LeaderId(battle), otherSpouseId);

                var started = Server.GetRegisteredObject<MapEvent>(startingBattle.MapEventId);
                marriages.OnMapEventStarted(started, started.AttackerSide.LeaderParty, started.DefenderSide.LeaderParty);
                return offer.CurrentOfferedPlayerClanHeroId != null;
            }

            foreach (var playerClanSpouseFights in new[] { true, false })
            {
                Assert.True(KeepsOffer(playerClanSpouseFights, practice, startingBattle: practice));
                Assert.True(KeepsOffer(playerClanSpouseFights, practice, startingBattle: ordinary));
                Assert.False(KeepsOffer(playerClanSpouseFights, ordinary, startingBattle: ordinary));
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenMarriageOffer_DuringAPracticeBattle_IsCancelledByAWarOnlyForAnotherReason(bool playerClanSpouseFights)
    {
        var ordinary = CreateServerMapEvent();
        var otherOrdinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var playerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var otherSpouseId = TestEnvironment.CreateRegisteredObject<Hero>();
        var unrelatedClanId = TestEnvironment.CreateRegisteredObject<Clan>();

        Server.Call(() =>
        {
            var marriages = ObjectHelper.SkipConstructor<MarriageOfferCampaignBehavior>();
            var playerClan = Server.GetRegisteredObject<Hero>(playerHeroId).Clan;
            var unrelatedClan = Server.GetRegisteredObject<Clan>(unrelatedClanId);

            // The fighter is in the battle as the player's clan goes to war, with the clan of the other clan's spouse or a third one.
            bool KeepsOffer(MapEventContext battle, string spouseId, bool withOtherSpousesClan)
            {
                var offer = OpenMarriageOffer(playerHeroId, playerClanSpouseFights, LeaderId(battle), spouseId);
                var otherSpousesClan = Server.GetRegisteredObject<Hero>(offer.CurrentOfferedOtherClanHeroId).Clan;
                Assert.NotSame(playerClan, otherSpousesClan);
                Assert.False(playerClan.IsAtWarWith(otherSpousesClan));
                var enemy = withOtherSpousesClan ? otherSpousesClan : unrelatedClan;
                FactionManager.DeclareWar(playerClan, enemy);

                marriages.OnWarDeclared(playerClan, enemy, DeclareWarAction.DeclareWarDetail.Default);
                return offer.CurrentOfferedPlayerClanHeroId != null;
            }

            Assert.False(KeepsOffer(ordinary, otherSpouseId, withOtherSpousesClan: false));
            Assert.True(KeepsOffer(practice, otherSpouseId, withOtherSpousesClan: false));
            Assert.False(KeepsOffer(practice, LeaderId(otherOrdinary), withOtherSpousesClan: false));
            Assert.False(KeepsOffer(practice, otherSpouseId, withOtherSpousesClan: true));
        });
    }

    [Fact]
    public void ScoreboardOfPracticeBattle_ShowsNoRewards_LiveOrCached()
    {
        var ctx = CreateServerMapEvent();
        var outsiderId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        var encounter = SetMockPlayerEncounter(Server, mapEventId: ctx.MapEventId);

        Server.Call(() =>
        {
            var mapEvent = Server.GetRegisteredObject<MapEvent>(ctx.MapEventId);
            var winner = mapEvent.AttackerSide.Parties[0];
            winner.SetRenownInfluenceAndMoraleOnBattleEnd(new ExplainedNumber(10f), new ExplainedNumber(10f), new ExplainedNumber(10f));
            Server.Resolve<IMainPartyBattleRewardsCache>().Capture(mapEvent, winner, 0.5f);
            // Live from the main party's place in the battle, or cached once the main party is on neither side.
            (float Renown, float LootRate) Shown(string mainPartyId)
            {
                Campaign.Current.MainParty = Server.GetRegisteredObject<MobileParty>(mainPartyId);
                encounter.GetBattleRewards(out var renown, out _, out _, out var lootRate, out _);
                return (renown.ResultNumber, lootRate);
            }

            Assert.Equal(10f, Shown(ctx.AttackerPartyId).Renown);
            Assert.Equal((10f, 0.5f), Shown(outsiderId));

            Server.Resolve<IPracticeBattleRegistry>().Mark(mapEvent);

            Assert.Equal((0f, 0f), Shown(ctx.AttackerPartyId));
            Assert.Equal((0f, 0f), Shown(outsiderId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void PlayersEnteringTheCampaign_AreToldWhichBattlesArePractice_AlsoWhenTheirMissionIsAlreadyOpen()
    {
        var rejoiner = Clients.First();
        var bystander = Clients.Last();
        var troopId = TestEnvironment.CreateRegisteredObject<CharacterObject>();
        var practice = CreateBattleOfConnectedPlayer(rejoiner, "PracticeRejoiner");
        var ordinary = CreateBattleOfConnectedPlayer(bystander, "OrdinaryRejoiner");
        MarkOnServer(practice.MapEventId);
        // A returning player's mission can open before the marks that follow their catch-up.
        rejoiner.Call(() =>
        {
            BattleSpawnGate.BeginBattle(practice.MapEventId);
            rejoiner.Resolve<IMessageBroker>().Publish(this, new PlayerEnteredBattle(rejoiner.GetRegisteredObject<MapEvent>(practice.MapEventId)));
        });
        using var fixture = new MissionEngineFixture();
        // The battle reached every client before the server marked it, and the mark did not go with it.
        Assert.True(DeathChance(fixture, rejoiner, troopId) > 0f);

        // The bystander is told too, because that player may join the practice battle.
        Server.Call(() =>
        {
            foreach (var client in new[] { rejoiner, bystander })
                Server.Resolve<IMessageBroker>().Publish(this, new PlayerCampaignSynchronized(client.NetPeer));
        });
        Server.PumpGameThread();
        rejoiner.PumpGameThread();
        bystander.PumpGameThread();

        Assert.Equal(0f, DeathChance(fixture, rejoiner, troopId));
        foreach (var client in new[] { rejoiner, bystander })
        {
            Assert.True(IsMarkedOn(client, practice.MapEventId));
            Assert.False(IsMarkedOn(client, ordinary.MapEventId));
        }
    }

    private MapEventContext CreateBattleOfConnectedPlayer(EnvironmentInstance client, string controllerId)
    {
        var (_, partyId) = CreatePlayerHeroParty(controllerId);
        TestEnvironment.ConnectRegisteredPlayer(client, controllerId);
        return CreateServerMapEvent(attackerId: partyId);
    }

    // The sandbox model's chance that a downed troop of this kind dies in the client's current mission.
    private float DeathChance(MissionEngineFixture fixture, EnvironmentInstance client, string troopId)
    {
        var chance = 0f;
        client.Call(() =>
        {
            // The sandbox knockout model asks the party healing model for the survival chance.
            UseModels(client, new DefaultPartyHealingModel());
            var victim = SpawnTroop(fixture.CreateMission(client), client.GetRegisteredObject<CharacterObject>(troopId));
            chance = new SandboxAgentDecideKilledOrUnconsciousModel().GetAgentStateProbability(null, victim, DamageTypes.Cut, default, out _);
        }, MapEventDisabledMethods);
        return chance;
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
    public void AttackInPracticeBattle_StartsNoWar()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);

        Server.Call(() =>
        {
            EnsureEncounterModel();
            // Each battle's two parties lead their own neutral clans, so an ordinary attack turns them hostile.
            (bool AtWar, int Relation) Attack(string mapEventId)
            {
                var mapEvent = Server.GetRegisteredObject<MapEvent>(mapEventId);
                var attacker = mapEvent.AttackerSide.LeaderParty;
                var defenderFaction = mapEvent.DefenderSide.LeaderParty.MapFaction;
                Assert.False(attacker.MapFaction.IsAtWarWith(defenderFaction));
                var relationBefore = attacker.LeaderHero.GetRelation(defenderFaction.Leader);

                MapEventHostileActionConsequences.Apply(mapEvent, attacker, "practice test attack");

                return (attacker.MapFaction.IsAtWarWith(defenderFaction),
                    attacker.LeaderHero.GetRelation(defenderFaction.Leader) - relationBefore);
            }

            Assert.Equal((true, -10), Attack(ordinary.MapEventId));
            Assert.Equal((false, 0), Attack(practice.MapEventId));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void PartiesInOrJoiningThePracticeBattle_AreExemptFromHostileActions()
    {
        var ordinary = CreateServerMapEvent();
        var practice = CreateServerMapEvent();
        MarkOnServer(practice.MapEventId);
        var joinerId = TestEnvironment.CreateRegisteredObject<MobileParty>();

        Server.Call(() =>
        {
            EnsureEncounterModel();
            // The battle menu asks the same model whether to warn that fighting the other party will cause a war.
            var model = Campaign.Current.Models.EncounterModel;
            var ordinaryBattle = Server.GetRegisteredObject<MapEvent>(ordinary.MapEventId);
            var practiceBattle = Server.GetRegisteredObject<MapEvent>(practice.MapEventId);
            var practiceAttacker = practiceBattle.AttackerSide.LeaderParty;
            var practiceDefender = practiceBattle.DefenderSide.LeaderParty;

            Assert.False(model.IsEncounterExemptFromHostileActions(
                ordinaryBattle.AttackerSide.LeaderParty, ordinaryBattle.DefenderSide.LeaderParty));
            Assert.True(model.IsEncounterExemptFromHostileActions(practiceAttacker, practiceDefender));
            Assert.True(model.IsEncounterExemptFromHostileActions(practiceDefender, practiceAttacker));
            Assert.False(model.IsEncounterExemptFromHostileActions(ordinaryBattle.AttackerSide.LeaderParty, practiceDefender));
            Assert.False(model.IsEncounterExemptFromHostileActions(practiceDefender, ordinaryBattle.AttackerSide.LeaderParty));

            // Its menu opens before the server's answer puts the joiner on a side.
            var joiner = Server.GetRegisteredObject<MobileParty>(joinerId).Party;
            Assert.True(model.IsEncounterExemptFromHostileActions(joiner, practiceDefender));
            Assert.False(model.IsEncounterExemptFromHostileActions(joiner, ordinaryBattle.DefenderSide.LeaderParty));
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void LatePracticeMark_ReopensTheBattleMenuOnlyOnTheMapAndForThatBattle()
    {
        var client = Clients.First();
        var practice = CreateServerMapEvent();
        var otherPractice = CreateServerMapEvent();
        var practiceUnderOtherMenu = CreateServerMapEvent();
        var practiceUnderMission = CreateServerMapEvent();
        SetMockPlayerEncounter(client, practice.DefenderPartyId, practice.MapEventId);
        MapState? map = null;
        client.Call(() =>
        {
            map = Game.Current.GameStateManager.CreateState<MapState>();
            map._menuContext = ObjectHelper.SkipConstructor<MenuContext>();
            map._menuContext.GameMenu = ObjectHelper.SkipConstructor<GameMenu>();
            map._menuContext.GameMenu.StringId = "encounter";
            Game.Current.GameStateManager._gameStates.Add(map);
        });
        using var menus = new MethodCallRecorder(Priority.First, AccessTools.Method(typeof(GameMenu), nameof(GameMenu.SwitchToMenu)));

        ReceiveMark(otherPractice.MapEventId);
        Assert.Empty(menus.MenusFor(client));

        ReceiveMark(practice.MapEventId);
        Assert.True(IsMarkedOn(client, practice.MapEventId));
        Assert.Equal(new[] { "encounter" }, menus.MenusFor(client));

        // A second mark changes nothing for a player who has it.
        ReceiveMark(practice.MapEventId);

        // Another menu stays open, and so does the battle menu under a mission.
        SetMockPlayerEncounter(client, practiceUnderOtherMenu.DefenderPartyId, practiceUnderOtherMenu.MapEventId);
        client.Call(() => map!._menuContext.GameMenu.StringId = "join_encounter");
        ReceiveMark(practiceUnderOtherMenu.MapEventId);
        SetMockPlayerEncounter(client, practiceUnderMission.DefenderPartyId, practiceUnderMission.MapEventId);
        client.Call(() =>
        {
            map!._menuContext.GameMenu.StringId = "encounter";
            Game.Current.GameStateManager._gameStates.Add(ObjectHelper.SkipConstructor<MissionState>());
        });
        ReceiveMark(practiceUnderMission.MapEventId);
        Assert.Single(menus.MenusFor(client));

        void ReceiveMark(string mapEventId)
        {
            client.SimulateMessage(Server.NetPeer, new NetworkPracticeBattleMarked(mapEventId));
            client.PumpGameThread();
        }
    }

    [Fact]
    public void PracticeWin_GivesNoRelationOrIncidentRewards_WhileAnOrdinaryWinDoes()
    {
        var ordinary = CreateBattleOfConnectedPlayer(Clients.First(), "OrdinaryWinner");
        var practice = CreateBattleOfConnectedPlayer(Clients.Last(), "PracticeWinner");
        var ordinaryLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        var practiceLordId = TestEnvironment.CreateRegisteredObject<Hero>();
        MarkOnServer(practice.MapEventId);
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
            UseModels(Server, incidentModel);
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
        MarkOnServer(practice.MapEventId);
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

    private string LeaderId(MapEventContext battle)
    {
        Assert.True(Server.ObjectManager.TryGetId(
            Server.GetRegisteredObject<MobileParty>(battle.AttackerPartyId).LeaderHero, out string leaderId));
        return leaderId;
    }

    /// <summary>
    /// Opens an offer with one spouse in the battle, from the player's clan or from the other one. The player's side
    /// shares the player's clan, as in a real offer.
    /// </summary>
    private MarriageOfferData OpenMarriageOffer(string playerHeroId, bool playerClanSpouseFights, string fighterId, string otherSpouseId)
    {
        var offer = playerClanSpouseFights
            ? new MarriageOfferData(fighterId, otherSpouseId, 0)
            : new MarriageOfferData(otherSpouseId, fighterId, 0);
        Server.GetRegisteredObject<Hero>(offer.CurrentOfferedPlayerClanHeroId).Clan = Server.GetRegisteredObject<Hero>(playerHeroId).Clan;
        Server.Resolve<ICoopSessionProvider>().CoopSession.AgingPlayerData.PlayerMarriageOffers[playerHeroId] = offer;
        return offer;
    }

    private void MarkOnServer(string mapEventId)
        => Server.Call(() => Server.Resolve<IPracticeBattleRegistry>().Mark(Server.GetRegisteredObject<MapEvent>(mapEventId)));

    private static bool IsMarkedOn(EnvironmentInstance instance, string mapEventId)
    {
        var marked = false;
        instance.Call(() => marked = instance.Resolve<IPracticeBattleRegistry>()
            .IsPractice(instance.GetRegisteredObject<MapEvent>(mapEventId)));
        return marked;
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

    // Call inside instance.Call: puts each model in place of any installed model of the same kind.
    private static void UseModels(EnvironmentInstance instance, params GameModel[] added)
    {
        static Type Kind(GameModel model)
        {
            var type = model.GetType();
            while (!type.IsAbstract) type = type.BaseType!;
            return type;
        }

        var models = (Campaign.Current.Models?.GetGameModels() ?? Enumerable.Empty<GameModel>())
            .Where(model => !added.Any(newModel => Kind(newModel).IsInstanceOfType(model)))
            .Concat(added)
            .ToList();
        var gameModels = new GameModels(models);
        instance.GameInstance.Game._gameModelManagers[typeof(GameModels)] = gameModels;
        Campaign.Current._gameModels = gameModels;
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

    /// <summary>Every hit is worth the same XP, without reading the troops' power or perks.</summary>
    private sealed class FixedHitXpModel : DefaultCombatXpModel
    {
        public override ExplainedNumber GetXpFromHit(CharacterObject attackerTroop, CharacterObject captain, CharacterObject attackedTroop,
            PartyBase attackerParty, int damage, bool isFatal, MissionTypeEnum missionType) => new(40f);
    }

    /// <summary>Commits each troop's battle XP as is, without the perk bonuses or shared XP the default model adds.</summary>
    private sealed class PassThroughTrainingModel : DefaultPartyTrainingModel
    {
        public override ExplainedNumber CalculateXpGainFromBattles(FlattenedTroopRosterElement troopRosterElement, PartyBase party)
            => new(troopRosterElement.XpGained);

        public override int GenerateSharedXp(CharacterObject troop, int xp, MobileParty mobileParty) => 0;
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
