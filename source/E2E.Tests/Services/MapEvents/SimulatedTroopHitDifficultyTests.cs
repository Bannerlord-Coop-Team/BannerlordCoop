using Common.Util;
using GameInterface;
using Moq;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ComponentInterfaces;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using Xunit;
using Xunit.Abstractions;

namespace E2E.Tests.Services.MapEvents;

/// <summary>Verifies auto-resolve troop hit difficulty scaling in a co-op session and after returning to single player.</summary>
public class SimulatedTroopHitDifficultyTests : MapEventTestBase
{
    private const int UnscaledHitDamage = 10;
    private const int ScaledHitDamage = 5;

    public SimulatedTroopHitDifficultyTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void SimulatedHit_OnServer_ScalesOnlyPlayerPartyDamageByDifficulty()
    {
        var context = CreateServerMapEvent();
        RegisterAsPlayerParty("1", TestEnvironment.CreateRegisteredObject<Hero>(), context.AttackerPartyId);
        var attackerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var defenderHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var (mapEvent, attackerHero, defenderHero) = ArrangeSimulatedHit(context, attackerHeroId, defenderHeroId);
            int attackerHitPoints = attackerHero.HitPoints;
            int defenderHitPoints = defenderHero.HitPoints;

            RunWithSimulatedHitModels(hitDamage =>
            {
                // The defender strikes the player-party attacker.
                mapEvent.SimulateSingleTroopHit(BattleSideEnum.Defender, 0f, 1f, 1f);
                // The player-party attacker strikes the AI defender.
                mapEvent.SimulateSingleTroopHit(BattleSideEnum.Attacker, 0f, 1f, 1f);

                Assert.Equal(attackerHitPoints - ScaledHitDamage, attackerHero.HitPoints);
                Assert.Equal(defenderHitPoints - UnscaledHitDamage, defenderHero.HitPoints);
                Assert.Equal(new[] { ScaledHitDamage, UnscaledHitDamage }, hitDamage);
            });
        }, MapEventDisabledMethods);
    }

    [Fact]
    public void SimulatedHit_WithoutCoopSession_UsesVanillaMainPartyRule()
    {
        var context = CreateServerMapEvent();
        var attackerHeroId = TestEnvironment.CreateRegisteredObject<Hero>();
        var defenderHeroId = TestEnvironment.CreateRegisteredObject<Hero>();

        Server.Call(() =>
        {
            var (mapEvent, attackerHero, defenderHero) = ArrangeSimulatedHit(context, attackerHeroId, defenderHeroId);
            var attackerParty = Server.GetRegisteredObject<MobileParty>(context.AttackerPartyId);
            // Assign MainParty after SimulateBattleSetup so headless setup skips BannerlordConfig.
            using (new AllowedThread()) Campaign.Current.MainParty = attackerParty;
            int attackerHitPoints = attackerHero.HitPoints;
            int defenderHitPoints = defenderHero.HitPoints;

            Assert.True(ContainerProvider.TryGetContainer(out var activeScope));
            ContainerProvider.Clear();
            try
            {
                RunWithSimulatedHitModels(hitDamage =>
                {
                    // Main party struck outside a player simulation.
                    mapEvent.IsPlayerSimulation = false;
                    mapEvent.SimulateSingleTroopHit(BattleSideEnum.Defender, 0f, 1f, 1f);
                    Assert.Equal(attackerHitPoints - UnscaledHitDamage, attackerHero.HitPoints);

                    // Main party struck in a player simulation.
                    mapEvent.IsPlayerSimulation = true;
                    mapEvent.SimulateSingleTroopHit(BattleSideEnum.Defender, 0f, 1f, 1f);
                    Assert.Equal(attackerHitPoints - (UnscaledHitDamage + ScaledHitDamage), attackerHero.HitPoints);

                    // AI defender struck in a player simulation.
                    mapEvent.SimulateSingleTroopHit(BattleSideEnum.Attacker, 0f, 1f, 1f);
                    Assert.Equal(defenderHitPoints - UnscaledHitDamage, defenderHero.HitPoints);
                    Assert.Equal(new[] { UnscaledHitDamage, ScaledHitDamage, UnscaledHitDamage }, hitDamage);
                });
            }
            finally
            {
                ContainerProvider.SetContainer(activeScope);
            }
        }, MapEventDisabledMethods);
    }

    private (MapEvent MapEvent, Hero AttackerHero, Hero DefenderHero) ArrangeSimulatedHit(
        MapEventContext context,
        string attackerHeroId,
        string defenderHeroId)
    {
        var mapEvent = Server.GetRegisteredObject<MapEvent>(context.MapEventId);
        var attackerHero = Server.GetRegisteredObject<Hero>(attackerHeroId);
        var defenderHero = Server.GetRegisteredObject<Hero>(defenderHeroId);
        // Each side only holds one healthy hero, so every hit lands on it and shows up in its hit points.
        using (new AllowedThread())
        {
            KeepOnlyHero(context.AttackerPartyId, attackerHero);
            KeepOnlyHero(context.DefenderPartyId, defenderHero);
        }
        mapEvent.SimulateBattleSetup(null);
        return (mapEvent, attackerHero, defenderHero);
    }

    private void KeepOnlyHero(string partyId, Hero hero)
    {
        hero.HitPoints = hero.CharacterObject.MaxHitPoints();
        var roster = Server.GetRegisteredObject<MobileParty>(partyId).MemberRoster;
        roster.Clear();
        roster.AddToCounts(hero.CharacterObject, 1);
    }

    private static void RunWithSimulatedHitModels(Action<List<int>> exercise)
    {
        var models = Campaign.Current.Models;
        var previousCombatModel = models.CombatSimulationModel;
        var previousXpModel = models.CombatXpModel;
        var previousDifficultyModel = models.DifficultyModel;
        var combatModel = new Mock<CombatSimulationModel>();
        // Even unscaled this hit leaves a full health hero standing.
        combatModel.Setup(m => m.SimulateHit(It.IsAny<CharacterObject>(), It.IsAny<CharacterObject>(), It.IsAny<PartyBase>(),
            It.IsAny<PartyBase>(), It.IsAny<float>(), It.IsAny<MapEvent>(), It.IsAny<BattleEnvironment>(), It.IsAny<float>(), It.IsAny<float>()))
            .Returns(new ExplainedNumber(UnscaledHitDamage));
        // The striker's hit reward should get the same damage the struck hero takes.
        var hitDamage = new List<int>();
        var xpModel = new Mock<CombatXpModel>();
        xpModel.Setup(m => m.GetXpFromHit(It.IsAny<CharacterObject>(), It.IsAny<CharacterObject>(), It.IsAny<CharacterObject>(),
            It.IsAny<PartyBase>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CombatXpModel.MissionTypeEnum>()))
            .Callback<CharacterObject, CharacterObject, CharacterObject, PartyBase, int, bool, CombatXpModel.MissionTypeEnum>(
                (_, _, _, _, damage, _, _) => hitDamage.Add(damage));
        try
        {
            models.CombatSimulationModel = combatModel.Object;
            models.CombatXpModel = xpModel.Object;
            models.DifficultyModel = Mock.Of<DifficultyModel>(m => m.GetPlayerTroopsReceivedDamageMultiplier() == (float)ScaledHitDamage / UnscaledHitDamage);
            exercise(hitDamage);
        }
        finally
        {
            models.CombatSimulationModel = previousCombatModel;
            models.CombatXpModel = previousXpModel;
            models.DifficultyModel = previousDifficultyModel;
        }
    }
}
