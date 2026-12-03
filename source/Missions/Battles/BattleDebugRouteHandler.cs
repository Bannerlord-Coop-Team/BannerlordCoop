using Common;
using Common.Logging;
using Common.Messaging;
#if DEBUG
using GameInterface;
#endif
using GameInterface.Services.GameDebug.Messages;
using Serilog;
using System;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

internal class BattleDebugRouteHandler : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleDebugRouteHandler>();

    private readonly IMessageBroker messageBroker;

    public BattleDebugRouteHandler(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        messageBroker.Subscribe<NetworkRouteBattleEnemies>(Handle);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkRouteBattleEnemies>(Handle);
    }

    private void Handle(MessagePayload<NetworkRouteBattleEnemies> payload)
    {
        if (ModInformation.IsServer) return;

        GameThread.RunSafe(() =>
        {
            var mission = Mission.Current;
            var controller = mission?.GetMissionBehavior<CoopBattleController>();
            var playerTeam = mission?.PlayerTeam;
            if (mission == null ||
                controller == null ||
                playerTeam == null ||
                controller.Session.InstanceId != payload.What.MapEventId ||
                !controller.Session.IsLocalHost)
            {
                return;
            }

            var enemySide = payload.What.Side ?? (playerTeam.Side == BattleSideEnum.Attacker
                ? BattleSideEnum.Defender
                : BattleSideEnum.Attacker);
#if DEBUG
            if (payload.What.PanicAgentId != Guid.Empty)
            {
                if (ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry)
                    && registry.TryGetAgentInfo(payload.What.PanicAgentId, out var info)
                    && controller.Session.IsOwn(info.CurrentAuthority)
                    && info.Agent is Agent agent && agent.IsActive() && agent.IsHuman && agent.IsAIControlled
                    && !agent.IsRunningAway && agent.Formation != null && agent.Team?.Side == enemySide)
                {
                    mission.OnAgentPanicked(agent);
                    Logger.Information("[BattleDebug] Queued native morale panic for {AgentId} in {MapEventId}",
                        info.AgentId, payload.What.MapEventId);
                }
                return;
            }
#endif
            if ((enemySide != BattleSideEnum.Attacker && enemySide != BattleSideEnum.Defender) ||
                payload.What.EnemiesToLeaveFighting < 0) return;
            var enemies = mission.Agents
                .Where(agent =>
                    agent.IsActive() &&
                    agent.IsHuman &&
                    agent.Team?.Side == enemySide &&
                    !agent.IsRunningAway)
                .ToArray();
            var routeCount = Math.Max(0, enemies.Length - payload.What.EnemiesToLeaveFighting);

            for (int i = 0; i < routeCount; i++)
                enemies[i].Retreat(mission.GetClosestFleePositionForAgent(enemies[i]));

            Logger.Information(
                "[BattleDebug] Ordered {RoutedCount}/{EnemyCount} authoritative agents to retreat for {MapEventId} on {Side}",
                routeCount,
                enemies.Length,
                payload.What.MapEventId,
                enemySide);
        });
    }
}
