using System;

namespace GameInterface.Services.Issues.Quests.FamilyFeud;

/// <summary>The owner can see these mission facts even when the spectator or the culprit wins the fight.</summary>
[Flags]
internal enum FamilyFeudBranch : byte
{
    None = 0,
    Recruit = 1,
    OwnerKnockedOut = 2,
    CulpritDead = 4,
    Betrayed = 8,
    Persuaded = 16,
    NotableKnockedDown = 32
}
