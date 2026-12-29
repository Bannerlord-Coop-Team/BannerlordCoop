namespace GameInterface.Services.Issues.Quests.RivalGangMovingIn;

/// <summary>The owner reports the result and the side taken in a single branch.</summary>
internal enum RivalGangMovingInBranch : byte
{
    StartFight = 1,
    AbortFight,
    LoyalVictory,
    LoyalDefeat,
    BetrayalVictory,
    BetrayalDefeat,
    HandIn,
    LoyalRetreat,
    BetrayalRetreat,
}
