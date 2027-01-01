namespace GameInterface.Services.Issues.Quests.CapturedByBountyHunters;

/// <summary>Decides how the quest ends while the winning raiders are still inside the hideout.</summary>
internal static class CapturedByBountyHuntersBattleService
{
    internal static CapturedByBountyHuntersBattleEnd ClassifyBattleEnd(
        bool ownerCapturedLosing, bool raidersWonAtTarget, bool ownerStillFighting, bool ownerHasParty, bool hideoutEmpty)
    {
        if (ownerCapturedLosing) return CapturedByBountyHuntersBattleEnd.OwnerLost;
        if (raidersWonAtTarget && !ownerStillFighting) return CapturedByBountyHuntersBattleEnd.ClearedByOthers;
        if (ownerHasParty) return CapturedByBountyHuntersBattleEnd.RunVanilla;

        // Vanilla can't tie a battle to an owner without a party, so repeat its empty-hideout check here.
        return hideoutEmpty ? CapturedByBountyHuntersBattleEnd.ClearedByOthers : CapturedByBountyHuntersBattleEnd.Ignored;
    }
}
