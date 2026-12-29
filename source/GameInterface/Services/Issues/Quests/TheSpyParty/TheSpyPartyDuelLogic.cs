using SandBox.Missions.MissionLogics.Arena;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>Leave a canceled duel even when the quest ended before the arena finished loading.</summary>
internal sealed class TheSpyPartyDuelLogic : MissionLogic
{
    private readonly Quest quest;
    private bool loaded;

    public TheSpyPartyDuelLogic(Quest quest) => this.quest = quest;

    // FinishMissionLoading ticks twice before AfterStart and resets the mission state to Continuing.
    public override void OnAfterMissionLoadingFinished() => loaded = true;

    public override void OnMissionTick(float dt)
    {
        if (loaded && !quest.IsOngoing && !Mission.MissionEnded) Mission.EndMission();
    }

    public override void OnRemoveBehavior()
    {
        // Vanilla only releases this static callback on a knockout.
        if (ArenaDuelMissionController._onDuelEnd?.Target == quest)
            ArenaDuelMissionController._onDuelEnd = null;
    }
}
