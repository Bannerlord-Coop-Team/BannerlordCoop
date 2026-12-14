namespace GameInterface.Services.Education.Messages;

public enum EducationStageUpdateResult
{
    Applied,

    // The sender has no pending education for this child, it was cancelled or passed to another player
    NotEducator,

    // The choices aren't on the stage the server builds now, a parent's attributes changed while the screen was open
    StageChanged,
}
