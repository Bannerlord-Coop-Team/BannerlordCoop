#if DEBUG
using Common;
using Common.Commands;
using Common.Network;
using GameInterface;
using GameInterface.Services.GameDebug.Messages;
using GameInterface.Services.ObjectManager;
using System;
using System.Linq;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Selects a formed enemy and requests its native morale panic in a live test.</summary>
internal sealed class MoralePanicCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.battle";
    public string Name => "morale_panic";
    public string Description => "Selects a formed enemy on the battle authority or requests a panic from the server.";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "select on the authority or trigger on the server"),
        new ExpectedArgs("map_event_id", "The active map event for trigger", isRequired: false),
        new ExpectedArgs("agent_id", "The selected enemy agent for trigger", isRequired: false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (ModInformation.IsServer && args[0] == "trigger" && args.Count == 3
            && Guid.TryParse(args[2], out var agentId) && agentId != Guid.Empty
            && ContainerProvider.TryResolve<IObjectManager>(out var objects)
            && objects.TryGetObjectWithLogging<MapEvent>(args[1], out var mapEvent) && !mapEvent.IsFinalized
            && ContainerProvider.TryResolve<INetwork>(out var network))
        {
            network.SendAll(new NetworkRouteBattleEnemies(args[1], agentId));
            return new CoopCommandResult(true, $"Requested morale panic for agent={agentId:N} mapEvent={args[1]}.");
        }

        if (ModInformation.IsClient && args[0] == "select" && args.Count == 1)
        {
            Mission mission = Mission.Current;
            var controller = mission?.GetMissionBehavior<CoopBattleController>();
            Team playerTeam = mission?.PlayerTeam;
            if (controller?.Session.IsLocalHost == true && controller.Deployment.IsCommitted && playerTeam != null
                && ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry))
            {
                var selected = registry.GetAgents(controller.Session.OwnControllerId)
                    .Where(info => info.Agent is Agent agent && agent.IsActive() && agent.IsHuman && agent.IsAIControlled
                        && !agent.IsRunningAway && agent.Formation != null && agent.Team?.Side == playerTeam.Side.GetOppositeSide())
                    .OrderBy(info => info.Agent.Index)
                    .FirstOrDefault();
                if (selected != null)
                    return new CoopCommandResult(true, $"Selected morale panic agent={selected.AgentId:N} "
                        + $"index={selected.Agent.Index} character={selected.Agent.Character.StringId} "
                        + $"mapEvent={controller.Session.InstanceId}.");
            }
        }

        return new CoopCommandResult(false, "Use select on the committed battle authority or trigger with its map event and agent on the server.",
            "panic_fixture_unavailable");
    }
}
#endif
