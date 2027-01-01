namespace GameInterface.Services.Issues.Quests.ArmyOfPoachers;

internal static class ArmyOfPoachersBattleService
{
    internal static ArmyOfPoachersBattleEnd ClassifyBattleEnd(
        bool ownerInvolved, bool ownerWon, bool readyToBeFinalized, bool poachersLost)
    {
        if (ownerInvolved)
        {
            return ownerWon ? ArmyOfPoachersBattleEnd.Won : ArmyOfPoachersBattleEnd.Lost;
        }

        // The owner started this fight but is no longer in it, so they fled or were captured.
        if (readyToBeFinalized)
        {
            return ArmyOfPoachersBattleEnd.Lost;
        }

        return poachersLost ? ArmyOfPoachersBattleEnd.Cancelled : ArmyOfPoachersBattleEnd.Ignored;
    }
}
