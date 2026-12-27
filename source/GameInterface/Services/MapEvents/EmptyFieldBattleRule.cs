using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents;

/// <summary>What one party of a battle has left to fight with, and whether the battle cost it men.</summary>
public readonly struct BattlePartyStrength
{
    public readonly BattleSideEnum Side;
    public readonly int TroopCount;
    /// <summary>Men killed or wounded in this battle. Men wounded before it don't count.</summary>
    public readonly bool LostMen;
    /// <summary>False when the server can't tell for sure that <see cref="TroopCount"/> is everyone the party has left.</summary>
    public readonly bool IsResolved;

    public BattlePartyStrength(BattleSideEnum side, int troopCount, bool lostMen, bool isResolved)
    {
        Side = side;
        TroopCount = troopCount;
        LostMen = lostMen;
        IsResolved = isResolved;
    }
}

public enum EmptyFieldBattleOutcome
{
    BothSidesHaveTroops,
    /// <summary>A side has no troops, but nobody is known to have beaten it.</summary>
    NoWinner,
    AttackerWon,
    DefenderWon
}

/// <summary>Tells a beaten side from one that is empty for another reason.</summary>
public interface IEmptyFieldBattleRule
{
    /// <summary>Decides how a field battle ends that a player enters while a side has nobody left to fight.</summary>
    EmptyFieldBattleOutcome Evaluate(IReadOnlyCollection<BattlePartyStrength> parties);
}

/// <inheritdoc cref="IEmptyFieldBattleRule"/>
public class EmptyFieldBattleRule : IEmptyFieldBattleRule
{
    public EmptyFieldBattleOutcome Evaluate(IReadOnlyCollection<BattlePartyStrength> parties)
    {
        bool attackerStands = parties.Any(party => party.Side == BattleSideEnum.Attacker && party.TroopCount > 0);
        bool defenderStands = parties.Any(party => party.Side == BattleSideEnum.Defender && party.TroopCount > 0);
        if (attackerStands && defenderStands) return EmptyFieldBattleOutcome.BothSidesHaveTroops;
        if (!attackerStands && !defenderStands) return EmptyFieldBattleOutcome.NoWinner;

        var emptySide = attackerStands ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
        bool allReservesResolved = parties.All(party => party.IsResolved);
        bool emptySideLostMen = parties.Any(party => party.Side == emptySide && party.LostMen);
        if (!allReservesResolved || !emptySideLostMen) return EmptyFieldBattleOutcome.NoWinner;

        return attackerStands ? EmptyFieldBattleOutcome.AttackerWon : EmptyFieldBattleOutcome.DefenderWon;
    }
}
