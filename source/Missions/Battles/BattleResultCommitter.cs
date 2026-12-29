using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using Serilog;
using System;
using TaleWorlds.Core;

namespace Missions.Battles;

/// <summary>
/// Reports a concluded coop battle's <see cref="MissionResult"/> to the campaign server. The server reconciles
/// every current mission member before it applies the shared map-event result.
/// </summary>
public interface IBattleResultCommitter
{
    /// <summary>Report a resolved native mission result without waiting for the player to leave.</summary>
    void ReportResolvedResult(MissionResult result);

    /// <summary>Remember the host's resolved state until this client's deployment is safe to conclude.</summary>
    void AcceptResolvedState(BattleState battleState);

    /// <summary>
    /// Report the remembered state at the current host epoch, if one exists. The server keeps each member's last report, so
    /// a state already reported at this epoch is not sent again; a new epoch (host migration) reports again.
    /// </summary>
    void ReportAcceptedResult();

    /// <summary>Get the resolved state for a late joiner's mesh catch-up.</summary>
    bool TryGetResolvedState(out BattleState battleState);
}

/// <inheritdoc cref="IBattleResultCommitter"/>
public class BattleResultCommitter : IBattleResultCommitter
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleResultCommitter>();

    private readonly object resolvedStateGate = new object();
    private readonly IBattleNetwork battleNetwork;
    private readonly INetwork relayNetwork;
    private readonly IBattleSession session;
    private readonly IMessageBroker messageBroker;
    private BattleState resolvedState;
    private bool resolvedLocally;
    private BattleState reportedState;
    private int reportedEpoch;

    public BattleResultCommitter(IBattleNetwork battleNetwork, INetwork relayNetwork, IBattleSession session,
        IMessageBroker messageBroker)
    {
        this.battleNetwork = battleNetwork;
        this.relayNetwork = relayNetwork;
        this.session = session;
        this.messageBroker = messageBroker;
    }

    public void ReportResolvedResult(MissionResult result)
    {
        if (result == null)
        {
            return;
        }

        if (!EndsMission(result))
        {
            return;
        }

        if (!session.HasInstance)
        {
            return;
        }

        RememberResult(result.BattleState, local: true);
        ReportAcceptedResult();
    }

    public void AcceptResolvedState(BattleState battleState) => RememberResult(battleState, local: false);

    private void RememberResult(BattleState battleState, bool local)
    {
        if (!IsSupportedResultState(battleState)) return;

        lock (resolvedStateGate)
        {
            if (local && !resolvedLocally && resolvedState == battleState) return;
            resolvedLocally = local;
            resolvedState = battleState;
        }
    }

    public void ReportAcceptedResult()
    {
#if DEBUG
        // Retain the accepted result so turning the fixture off can report it normally.
        if (session.DebugWithholdCompletion) return;
#endif
        if (!session.HasInstance || !TryGetResolvedState(out var battleState))
            return;

        int hostEpoch = session.HostEpoch;
        lock (resolvedStateGate)
        {
            if (IsAlreadyReported(reportedState, reportedEpoch, battleState, hostEpoch)) return;

            reportedState = battleState;
            reportedEpoch = hostEpoch;
        }

        Logger.Information("[BattleSync] Reporting resolved mission result {State} for instance {Instance} at host epoch {Epoch}",
            battleState, session.InstanceId, hostEpoch);
        // Publish is synchronous and catches subscriber exceptions, so their reports go out first and can't block this one.
        messageBroker.Publish(this, new BattleResultReporting(session.InstanceId));
        relayNetwork.SendAll(new NetworkBattleResultReady(session.InstanceId, battleState, hostEpoch));

        if (session.IsLocalHost)
        {
            battleNetwork.SendAll(new NetworkBattleResultSnapshot(
                session.InstanceId,
                session.OwnControllerId,
                hostEpoch,
                battleState));
        }
    }

    // Whether the same state was already reported at this host epoch.
    private static bool IsAlreadyReported(BattleState reportedState, int reportedEpoch, BattleState battleState, int hostEpoch)
        => IsSupportedResultState(reportedState) && reportedState == battleState && reportedEpoch == hostEpoch;

    public bool TryGetResolvedState(out BattleState battleState)
    {
        lock (resolvedStateGate)
        {
            // A local verdict can precede the return notice. Don't promote it to a host result or replay it to a joiner.
            if (resolvedLocally && resolvedState is BattleState.AttackerVictory or BattleState.DefenderVictory)
            {
                var losingSide = resolvedState == BattleState.AttackerVictory ? BattleSideEnum.Defender : BattleSideEnum.Attacker;
                if (CoopTroopSupplierRegistry.GetSupplier(session.InstanceId, losingSide)?.HasPendingReturn(DateTime.UtcNow) == true)
                    resolvedState = BattleState.None;
            }
            battleState = resolvedState;
        }

        return IsSupportedResultState(battleState);
    }

    /// <summary>
    /// Whether the result ends the mission: a win or a loss, or the walls' fall back to the keep, which is neither but
    /// still ends the walls.
    /// </summary>
    internal static bool EndsMission(MissionResult result)
        => result.BattleResolved || result.BattleState == BattleState.DefenderPullBack;

    internal static bool IsSupportedResultState(BattleState battleState)
        => battleState == BattleState.AttackerVictory
            || battleState == BattleState.DefenderVictory
            || battleState == BattleState.DefenderPullBack;
}
