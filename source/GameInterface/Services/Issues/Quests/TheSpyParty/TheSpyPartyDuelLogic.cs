using SandBox.Missions.MissionLogics.Arena;
using TaleWorlds.MountAndBlade;
using Quest = SandBox.Issues.TheSpyPartyIssueQuestBehavior.TheSpyPartyIssueQuest;

namespace GameInterface.Services.Issues.Quests.TheSpyParty;

/// <summary>Close canceled duels after loading and report decided duels before returning to the map.</summary>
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

    public override void OnEndMission()
    {
        if (!quest.IsOngoing || !quest._checkForBattleResult) return;

        // A siege can replace the town encounter. Use the same four branches as BeforeGameMenuOpenedEvent.
        if (quest._playerWonTheFight)
        {
            if (quest._playerManagedToFindSpy) quest.PlayerFoundTheSpyAndKilledHim();
            else quest.PlayerCouldNotFoundTheSpyAndKilledAnotherSuspect();
        }
        else if (quest._playerManagedToFindSpy) quest.PlayerFoundTheSpyButLostTheFight();
        else quest.PlayerCouldNotFoundTheSpyAndLostTheFight();
    }

    public override void OnRemoveBehavior()
    {
        // Vanilla only releases this static callback on a knockout.
        if (ArenaDuelMissionController._onDuelEnd?.Target == quest)
            ArenaDuelMissionController._onDuelEnd = null;
    }
}
