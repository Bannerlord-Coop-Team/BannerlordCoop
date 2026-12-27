using GameInterface.Services.MapEvents;
using System.Collections.Generic;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

/// <summary>Tests how a field battle ends that a player enters while a side has nobody left to fight.</summary>
public class EmptyFieldBattleRuleTests
{
    public static IEnumerable<object[]> Battles()
    {
        yield return Battle(EmptyFieldBattleOutcome.BothSidesHaveTroops, Attacker(5), Defender(3, lostMen: true));
        // One beaten party doesn't end the battle while another one can still fight.
        yield return Battle(EmptyFieldBattleOutcome.BothSidesHaveTroops, Attacker(5), Defender(0, lostMen: true), Defender(3));
        yield return Battle(EmptyFieldBattleOutcome.AttackerWon, Attacker(5), Defender(0, lostMen: true));
        yield return Battle(EmptyFieldBattleOutcome.DefenderWon, Attacker(0, lostMen: true), Defender(3));
        // Wounded before the battle, so nobody beat them.
        yield return Battle(EmptyFieldBattleOutcome.NoWinner, Attacker(5, lostMen: true), Defender(0));
        // The unresolved party may still have men.
        yield return Battle(EmptyFieldBattleOutcome.NoWinner,
            Attacker(5), Defender(0, lostMen: true), Defender(0, isResolved: false));
        yield return Battle(EmptyFieldBattleOutcome.NoWinner, Attacker(0, lostMen: true), Defender(0, lostMen: true));
    }

    [Theory]
    [MemberData(nameof(Battles))]
    public void Evaluate_ReturnsHowTheBattleEnds(EmptyFieldBattleOutcome expected, BattlePartyStrength[] parties)
    {
        Assert.Equal(expected, new EmptyFieldBattleRule().Evaluate(parties));
    }

    private static object[] Battle(EmptyFieldBattleOutcome expected, params BattlePartyStrength[] parties)
        => new object[] { expected, parties };

    private static BattlePartyStrength Attacker(int troopCount, bool lostMen = false, bool isResolved = true)
        => new(BattleSideEnum.Attacker, troopCount, lostMen, isResolved);

    private static BattlePartyStrength Defender(int troopCount, bool lostMen = false, bool isResolved = true)
        => new(BattleSideEnum.Defender, troopCount, lostMen, isResolved);
}
