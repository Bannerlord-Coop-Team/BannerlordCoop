namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound;

/// <summary>Only the owner sees the conversation choices and the result of the village fight.</summary>
internal enum NotableWantsDaughterFoundBranch : byte
{
    LetGo = 1,
    Persuaded,
    WonFight,
    Captured,
    LostFight,
    RescuedAfterRaid,
}
