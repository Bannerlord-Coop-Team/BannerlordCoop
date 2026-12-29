namespace GameInterface.Services.Issues.Quests.ProdigalSon;

/// <summary>The owner's dialogue and fight decisions, in the order they happen on that client.</summary>
internal enum ProdigalSonBranch : byte
{
    TalkedToLeader = 1,
    TriedPersuasion,
    WonFight,
    FreedSon,
    Persuaded,
    PaidDebt,
    LostFight,
}
