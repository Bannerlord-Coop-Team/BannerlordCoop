using Common.Network;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages.Leave;
using GameInterface.Services.MapEvents.TroopSupply;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

internal enum SiegeEntryResult
{
    Waiting,
    Entered,
    ReplayTimeout,
    NoExterior
}

/// <summary>Waits for the occupied flanks to be visible and reports the deployment decision to the campaign server.</summary>
public sealed class SiegeDeploymentCoordinator
{
    private readonly BattleContext context;
    private readonly INetwork relay;

    internal SiegeDeploymentCoordinator(BattleContext context, INetwork relay)
    {
        this.context = context;
        this.relay = relay;
    }

    internal bool HasReplays =>
        (context.Session.IsLocalHost || context.ReinforcementFielder.HasAgentReplay(context.Session.HostControllerId)) &&
        context.MissionContext.ControllersInMission.All(context.ReinforcementFielder.HasAgentReplay);

    // The join-info marker follows the last agent batch, even for a peer with no agents.
    private SiegeEntryResult Prepare(SiegeReliefDeployment relief)
    {
        if (relief.RequiresDefenderFlank && !HasReplays) return SiegeEntryResult.Waiting;
        return relief.TryPrepare() ? SiegeEntryResult.Entered : SiegeEntryResult.NoExterior;
    }

    internal bool TryPlaceReturnedHero(SiegeReliefDeployment relief, CoopAgentOrigin origin, AgentBuildData buildData,
        out string waitingFor)
    {
        waitingFor = null;
        if (!relief.HasPlayerReserve)
        {
            waitingFor = "player reserve";
            return false;
        }
        if (!relief.EnterOutside) return true;

        var result = Prepare(relief);
        if (result != SiegeEntryResult.Entered)
        {
            waitingFor = result == SiegeEntryResult.Waiting ? "peer replays" : "exterior ground";
            return false;
        }
        origin.DeployOutside = true;
        relief.Place(buildData);
        return true;
    }

    internal void ReportRefused(SiegeReliefDeployment relief)
    {
        if (relief.ShouldReportRefusal)
            relay.SendAll(new NetworkSiegeDeploymentResult(context.Session.InstanceId, accepted: false));
    }

    internal SiegeEntryResult TryEnter(SiegeReliefDeployment relief, bool deadlinePassed)
    {
        var result = Prepare(relief);
        if (result == SiegeEntryResult.Waiting && !deadlinePassed) return result;
        if (result != SiegeEntryResult.Entered)
        {
            ReportRefused(relief);
            return result == SiegeEntryResult.Waiting ? SiegeEntryResult.ReplayTimeout : result;
        }

        // Even an ordinary opening deployment consumes a pending camp join. A refused
        // retry later in the fight must leave that besieger in the camp.
        relay.SendAll(new NetworkSiegeDeploymentResult(context.Session.InstanceId, accepted: true));
        return result;
    }
}
