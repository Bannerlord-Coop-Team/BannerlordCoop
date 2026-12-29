using Common;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.GameDebug.Messages;
using Missions.Messages;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.Localization;

namespace Missions.Battles;

/// <summary>
/// Forwards the native result-ready callback to the coop battle result reporter, and leaves the mission when the server
/// ends this battle before it has a result.
/// </summary>
public class BattleResultReadyLogic : MissionLogic
{
    private readonly IBattleResultCommitter resultCommitter;
    private readonly ISiegeEngineStateReporter siegeEngineStateReporter;
    private readonly IMessageBroker messageBroker;
    private readonly IBattleSession session;
    private readonly IBattleDeploymentCoordinator deployment;
    private readonly INetwork relayNetwork;
    private bool hasResolvedMissionResult;
    private bool endRequestedWhileLoading;

    public BattleResultReadyLogic(
        IBattleResultCommitter resultCommitter,
        ISiegeEngineStateReporter siegeEngineStateReporter,
        IMessageBroker messageBroker,
        IBattleSession session,
        IBattleDeploymentCoordinator deployment,
        INetwork relayNetwork)
    {
        this.resultCommitter = resultCommitter;
        this.siegeEngineStateReporter = siegeEngineStateReporter;
        this.messageBroker = messageBroker;
        this.session = session;
        this.deployment = deployment;
        this.relayNetwork = relayNetwork;

        messageBroker.Subscribe<BattleHostAuthorityAcquired>(Handle_BattleHostAuthorityAcquired);
        messageBroker.Subscribe<NetworkEndBattleMission>(Handle_NetworkEndBattleMission);
    }

    public override void OnMissionResultReady(MissionResult missionResult)
    {
        if (missionResult != null && BattleResultCommitter.EndsMission(missionResult))
        {
            hasResolvedMissionResult = true;
            siegeEngineStateReporter.ReportConcludedIfHost();
        }

        resultCommitter.ReportResolvedResult(missionResult);
    }

    public override void OnEndMissionInternal()
    {
        messageBroker.Unsubscribe<BattleHostAuthorityAcquired>(Handle_BattleHostAuthorityAcquired);
        messageBroker.Unsubscribe<NetworkEndBattleMission>(Handle_NetworkEndBattleMission);
        base.OnEndMission();
    }

    private void Handle_BattleHostAuthorityAcquired(MessagePayload<BattleHostAuthorityAcquired> payload)
    {
        if (payload.What.MapEventId != session.InstanceId)
            return;

        GameThread.RunSafe(() =>
        {
            if (!session.IsLocalHost || !deployment.IsCommitted ||
                payload.What.MapEventId != session.InstanceId ||
                !resultCommitter.TryGetResolvedState(out _))
                return;

            siegeEngineStateReporter.ReportConcludedIfHost();
            resultCommitter.ReportAcceptedResult();
        }, context: nameof(Handle_BattleHostAuthorityAcquired));
    }

    // The server finalized this battle mid mission (a peace decision, say), so no result can be applied to it any more.
    // MissionEnded is already true while the scoreboard waits on other results, so skip only a mission tearing down.
    private void Handle_NetworkEndBattleMission(MessagePayload<NetworkEndBattleMission> payload)
    {
        if (payload.What.MapEventId != session.InstanceId)
            return;

        GameThread.RunSafe(() =>
        {
            // Mission is null once the finalized mission removed this behavior, which can happen before this action runs.
            if (Mission == null ||
                payload.What.MapEventId != session.InstanceId ||
                Mission.CurrentState == Mission.State.EndingNextFrame ||
                Mission.CurrentState == Mission.State.Over)
                return;

            // Ending a loading mission makes MissionState skip TickLoading, so wait for its first tick after loading.
            if (Mission.CurrentState != Mission.State.Continuing)
            {
                endRequestedWhileLoading = true;
                return;
            }

            EndBattleMission();
        }, context: nameof(Handle_NetworkEndBattleMission));
    }

    public override void OnMissionTick(float dt)
    {
        if (!endRequestedWhileLoading)
            return;

        endRequestedWhileLoading = false;
        EndBattleMission();
    }

    private void EndBattleMission()
    {
        var battleEnded = new TextObject("{=str_coop_battle_ended_returning_to_map}This battle has ended. Returning to the map.");
        messageBroker.Publish(this, new ShowLocalizedInformation(battleEnded));
        Mission.EndMission();
    }

    // Only report retreats triggered by the retreat action
    public override void OnRetreatMission()
    {
#if DEBUG
        if (session.DebugWithholdCompletion) return;
#endif
        if (!hasResolvedMissionResult && session.HasInstance) relayNetwork.SendAll(new NetworkBattleRetreated(session.InstanceId));
    }
}
