namespace GameInterface.Services.Issues.Quests.LandlordTrainingForRetainers;

/// <summary>
/// What became of the borrowed troops: the owner sent the veterans back, kept them, or lost every troop.
/// </summary>
internal enum LandlordTrainingForRetainersBranch : byte
{
    TroopsSentBack = 1,
    TroopsKept = 2,
    TroopsLost = 3,
}
