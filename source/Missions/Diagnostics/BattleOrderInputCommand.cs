#if DEBUG
using Common.Commands;
using Newtonsoft.Json;
using System;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;

namespace Missions.Diagnostics;

/// <summary>Issues native infantry orders and stages the issuer's equipment for a battle presentation check.</summary>
public sealed class BattleOrderInputCommand : ICoopCommand
{
    private readonly INetworkAgentRegistry registry;

    public BattleOrderInputCommand(INetworkAgentRegistry registry) => this.registry = registry;

    public string Prefix => "coop.debug.battle";
    public string Name => "order_presentation";
    public string Description => "Inspect or issue an infantry order in a local battle test.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "state, select, follow, charge, wider, wield, dismount, mount, focus, or clear_focus.", true),
        new ExpectedArgs("value", "Weapon slot, horse index, or agent id.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var mission = Mission.Current;
        var issuer = mission?.MainAgent;
        if (issuer == null || !issuer.IsActive() || !registry.TryGetAgentInfo(issuer, out var info))
            return Failed("No active registered main agent.");

        var orderController = mission.PlayerTeam?.PlayerOrderController;
        if ((args[0] is "select" or "follow" or "charge" or "wider" or "wield" or "dismount" or "mount")
            && !registry.IsLocallyControlled(info.AgentId))
            return Failed("The player agent is not locally controlled.");

        switch (args[0])
        {
            case "state":
                return Succeeded("LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
                {
                    agentId = info.AgentId,
                    index = issuer.Index,
                    mounted = issuer.HasMount,
                    horse = issuer.MountAgent?.Index,
                    mainHand = (int)issuer.GetPrimaryWieldedItemIndex(),
                    selected = orderController?.SelectedFormations.Count ?? 0,
                    availableHorses = mission.Agents.Where(agent => agent.IsMount && agent.IsActive() && agent.RiderAgent == null)
                        .OrderBy(agent => (agent.Position - issuer.Position).LengthSquared)
                        .Take(4).Select(agent => agent.Index).ToArray(),
                    weapons = Enumerable.Range(0, 4).Select(slot => issuer.Equipment[(EquipmentIndex)slot].Item?.StringId).ToArray(),
                }));
            case "select":
                if (orderController?.Owner != issuer)
                    return Failed("No local player order controller.");
                var infantry = mission.PlayerTeam.GetFormation(FormationClass.Infantry);
                if (infantry.CountOfUnits == 0 || !orderController.IsFormationSelectable(infantry))
                    return Failed("The player has no selectable infantry.");
                orderController.ClearSelectedFormations();
                orderController.SelectFormation(infantry);
                return Succeeded("ORDER_PRESENTATION selected=infantry");
            case "follow":
            case "charge":
            case "wider":
                if (orderController?.Owner != issuer || orderController.SelectedFormations.Count == 0)
                    return Failed("No locally controlled formation is selected.");
                if (args[0] == "follow")
                    orderController.SetOrderWithAgent(OrderType.FollowMe, issuer);
                else
                    orderController.SetOrder(args[0] == "charge" ? OrderType.Charge : OrderType.FormWider);
                return Succeeded($"ORDER_PRESENTATION issued={args[0]}");
            case "wield":
                if (args.Count != 2 || !int.TryParse(args[1], out int slot) || slot < -1 || slot > 3)
                    return Failed("Specify a weapon slot from 0 to 3, or -1 to sheathe.");
                if (slot < 0)
                    issuer.TryToSheathWeaponInHand(Agent.HandIndex.MainHand, Agent.WeaponWieldActionType.Instant);
                else if (issuer.Equipment[(EquipmentIndex)slot].Item == null)
                    return Failed("The requested weapon slot is empty.");
                else
                    issuer.TryToWieldWeaponInSlot((EquipmentIndex)slot, Agent.WeaponWieldActionType.Instant, isWieldedOnSpawn: false);
                return Succeeded($"ORDER_PRESENTATION wieldRequested={slot}");
            case "dismount":
                if (issuer.MountAgent == null) return Failed("The player is on foot.");
                issuer.Mount(issuer.MountAgent);
                return Succeeded("ORDER_PRESENTATION dismountRequested");
            case "mount":
                if (args.Count != 2 || !int.TryParse(args[1], out int index))
                    return Failed("Specify a riderless horse agent index from state.");
                var horse = mission.FindAgentWithIndex(index);
                if (horse == null || !horse.IsMount || horse.RiderAgent != null || issuer.HasMount)
                    return Failed("The horse is unavailable.");
                issuer.Mount(horse);
                return Succeeded($"ORDER_PRESENTATION mountRequested={index}");
            case "focus":
                if (args.Count != 2 || !Guid.TryParse(args[1], out Guid agentId)
                    || !registry.TryGetAgentInfo(agentId, out var subject) || subject.Agent?.IsActive() != true
                    || !(ScreenManager.TopScreen is MissionScreen screen) || screen.CombatCamera == null)
                {
                    return Failed("Specify a registered active issuer while the mission screen is visible.");
                }
                var previous = mission.GetMissionBehavior<BattleOrderEvidenceCamera>();
                if (previous != null) mission.RemoveMissionBehavior(previous);
                mission.AddMissionBehavior(new BattleOrderEvidenceCamera(subject.Agent, screen));
                return Succeeded($"ORDER_PRESENTATION focused={agentId:D}");
            case "clear_focus":
                var camera = mission.GetMissionBehavior<BattleOrderEvidenceCamera>();
                if (camera != null) mission.RemoveMissionBehavior(camera);
                return Succeeded("ORDER_PRESENTATION focusCleared");
            default:
                return Failed("Unknown order presentation action.");
        }
    }

    private static CoopCommandResult Succeeded(string output) => new CoopCommandResult(true, output);
    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}

/// <summary>Keeps the standard screenshot capture pointed at the order issuer on the observer.</summary>
internal sealed class BattleOrderEvidenceCamera : MissionBehavior
{
    private readonly Agent subject;
    private readonly MissionScreen screen;
    private readonly Camera previous;
    private Camera camera;

    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;

    internal BattleOrderEvidenceCamera(Agent subject, MissionScreen screen)
    {
        this.subject = subject;
        this.screen = screen;
        previous = screen.CustomCamera;
        camera = Camera.CreateCamera();
        camera.FillParametersFrom(screen.CombatCamera);
        screen.CustomCamera = camera;
    }

    public override void OnPreDisplayMissionTick(float dt)
    {
        if (ReferenceEquals(camera, null) || !subject.IsActive()) return;

        Vec3 facing = subject.LookDirection;
        facing.z = 0f;
        facing = facing.LengthSquared > 0.01f ? facing.NormalizedCopy() : Vec3.Forward;
        var right = new Vec3(-facing.y, facing.x, 0f);
        Vec3 target = subject.Position + Vec3.Up * 1.2f;
        camera.LookAt(target + facing * 3.2f + right * 1.9f + Vec3.Up * 0.7f, target, Vec3.Up);
    }

    public override void OnEndMission() => ReleaseCamera();
    public override void OnRemoveBehavior() => ReleaseCamera();

    private void ReleaseCamera()
    {
        if (ReferenceEquals(camera, null)) return;
        if (ReferenceEquals(screen.CustomCamera, camera)) screen.CustomCamera = previous;
        camera.ReleaseCamera();
        camera = null;
    }
}
#endif
