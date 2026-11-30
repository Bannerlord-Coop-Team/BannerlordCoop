using GameInterface.Services.SiegeEvents;
using Xunit;

namespace GameInterface.Tests.Services.SiegeEvents;

public class AiSiegeAssaultReadinessTests
{
    private readonly AiSiegeAssaultReadiness readiness = new AiSiegeAssaultReadiness();

    [Fact]
    public void StrongPreparedAttack_WithUsableEquipment_IsViable()
    {
        var result = readiness.Evaluate(new AiSiegeAssaultReadinessInput(
            attackerStrength: 200f,
            defenderStrength: 100f,
            settlementAdvantage: 1f,
            siegeElapsedHours: 96f,
            hasRam: true,
            hasSiegeTower: true,
            equipmentBuilt: 3,
            maximumEquipmentProgress: 0f));

        Assert.True(result.IsViable);
        Assert.Equal(2f, result.PowerRatioBeforeEquipment);
        Assert.True(result.AssaultChance > 0f);
    }

    [Theory]
    [InlineData(0.5f, 0.02f)] // Penalty 1.25 caps at 1; uncapped, the chance is negative.
    [InlineData(0.125f, 0.0465625f)] // Penalty 0.875 stays below the cap.
    public void UnfinishedEngine_WithMissingSlots_CapsOnlyPenaltiesAboveOne(float equipmentProgress, float expectedAssaultChance)
    {
        var result = readiness.Evaluate(new AiSiegeAssaultReadinessInput(
            attackerStrength: 200f,
            defenderStrength: 100f,
            settlementAdvantage: 1f,
            siegeElapsedHours: 96f,
            hasRam: true,
            hasSiegeTower: false,
            equipmentBuilt: 2,
            maximumEquipmentProgress: equipmentProgress));

        // The 2:1 power ratio is scaled by 2/3 for the built engines, then by 1 - 0.85 * penalty² and 0.1.
        Assert.Equal(expectedAssaultChance, result.AssaultChance, precision: 5);
    }

    [Fact]
    public void StrongAttack_WithoutBuiltEquipment_IsNotYetViable()
    {
        var result = readiness.Evaluate(new AiSiegeAssaultReadinessInput(
            attackerStrength: 200f,
            defenderStrength: 100f,
            settlementAdvantage: 1f,
            siegeElapsedHours: 96f,
            hasRam: false,
            hasSiegeTower: false,
            equipmentBuilt: 0,
            maximumEquipmentProgress: 0f));

        Assert.False(result.IsViable);
        Assert.Equal(0f, result.PowerRatioAfterEquipment);
    }

    [Fact]
    public void TimeAfterVanillaGracePeriod_ImprovesPowerRatio()
    {
        var atGracePeriod = readiness.Evaluate(CreateTimedInput(96f));
        var oneDayLater = readiness.Evaluate(CreateTimedInput(120f));

        Assert.True(oneDayLater.PowerRatioBeforeEquipment > atGracePeriod.PowerRatioBeforeEquipment);
    }

    [Fact]
    public void EmptyDefense_IsViableWithoutDividingPolicyFromVanilla()
    {
        var result = readiness.Evaluate(new AiSiegeAssaultReadinessInput(
            attackerStrength: 100f,
            defenderStrength: 0f,
            settlementAdvantage: 2f,
            siegeElapsedHours: 0f,
            hasRam: false,
            hasSiegeTower: false,
            equipmentBuilt: 0,
            maximumEquipmentProgress: 0f));

        Assert.True(result.IsViable);
    }

    [Fact]
    public void EmptyAttackAndDefense_IsNotViable()
    {
        var result = readiness.Evaluate(new AiSiegeAssaultReadinessInput(
            attackerStrength: 0f,
            defenderStrength: 0f,
            settlementAdvantage: 1f,
            siegeElapsedHours: 96f,
            hasRam: true,
            hasSiegeTower: true,
            equipmentBuilt: 3,
            maximumEquipmentProgress: 0f));

        Assert.True(float.IsNaN(result.PowerRatioBeforeEquipment));
        Assert.False(result.IsViable);
    }

    private static AiSiegeAssaultReadinessInput CreateTimedInput(float siegeElapsedHours)
    {
        return new AiSiegeAssaultReadinessInput(
            attackerStrength: 150f,
            defenderStrength: 100f,
            settlementAdvantage: 2f,
            siegeElapsedHours,
            hasRam: true,
            hasSiegeTower: true,
            equipmentBuilt: 3,
            maximumEquipmentProgress: 0f);
    }
}
