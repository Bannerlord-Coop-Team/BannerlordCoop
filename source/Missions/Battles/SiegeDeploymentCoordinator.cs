using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Library;

namespace Missions.Battles;

/// <summary>Waits for the occupied flanks to be visible and reports the deployment decision to the campaign server.</summary>
public sealed class SiegeDeploymentCoordinator
{
    private readonly BattleContext context;
    private readonly INetwork relay;
    private readonly Func<IEnumerable<Vec2>> pendingAttackers;

    internal SiegeDeploymentCoordinator(BattleContext context, INetwork relay, Func<IEnumerable<Vec2>> pendingAttackers)
    {
        this.context = context;
        this.relay = relay;
        this.pendingAttackers = pendingAttackers;
    }

    internal bool HasReplays =>
        (context.Session.IsLocalHost || context.ReinforcementFielder.HasAgentReplay(context.Session.HostControllerId)) &&
        context.MissionContext.ControllersInMission.All(context.ReinforcementFielder.HasAgentReplay);

    internal bool IsReady(SiegeReliefDeployment relief) => !relief.RequiresDefenderFlank || HasReplays;

    internal bool TryPrepare(SiegeReliefDeployment relief) => relief.TryPrepare(pendingAttackers);

    internal void ReportRefused(SiegeReliefDeployment relief)
    {
        if (relief.ShouldReportRefusal)
            relay.SendAll(new NetworkSiegeDeploymentResult(context.Session.InstanceId, accepted: false));
    }

    internal bool TryEnter(SiegeReliefDeployment relief)
    {
        if (!IsReady(relief) || !TryPrepare(relief))
        {
            ReportRefused(relief);
            return false;
        }

        // Even an ordinary opening deployment consumes a pending camp join. A refused
        // retry later in the fight must leave that besieger in the camp.
        relay.SendAll(new NetworkSiegeDeploymentResult(context.Session.InstanceId, accepted: true));
        return true;
    }
}
