#if DEBUG
using Common.Commands;
using GameInterface;
using Newtonsoft.Json;
using System;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;

namespace Missions.Diagnostics;

/// <summary>Drives native crouch input for the local battle hero and frames that hero on the observer.</summary>
public sealed class BattleStanceFixtureCoopCommand : ICoopCommand
{
    private Camera camera;
    private MissionScreen cameraScreen;

    public string Prefix => "coop.debug.battle";
    public string Name => "stance_fixture";
    public string Description => "Drives or observes native crouch and stand in a live test battle.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "Use crouch, stand, dismount, state, focus or unfocus."),
        new ExpectedArgs("agent_id", "Read or frame this active agent's network ID.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        Mission mission = Mission.Current;
        var battle = mission?.GetMissionBehavior<Battles.CoopBattleController>();
        if (battle == null || !battle.Deployment.IsCommitted ||
            !ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry))
            return Failed("An active and deployed co-op battle is required.");

        string action = args[0];
        if (action == "unfocus" && args.Count == 1)
        {
            ReleaseCamera();
            return Report("unfocused", null);
        }

        if (action == "state" || action == "focus")
        {
            CoopAgentInfo target = null;
            bool found = args.Count == 1
                ? mission.MainAgent != null && registry.TryGetAgentInfo(mission.MainAgent, out target)
                : Guid.TryParse(args[1], out Guid id) && registry.TryGetAgentInfo(id, out target);
            if (!found || !IsActiveHere(target.Agent, mission))
                return Failed("The requested agent is not active in this battle.");
            if (action == "focus" && !Focus(target.Agent))
                return Failed("The mission camera is unavailable or already overridden.");
            return Report(action, target);
        }

        Agent agent = mission.MainAgent;
        if (args.Count != 1 || !IsActiveHere(agent, mission) ||
            agent.Controller != AgentControllerType.Player || agent.IsUsingGameObject ||
            !registry.TryGetAgentInfo(agent, out var player) || !registry.IsLocallyControlled(player.AgentId))
            return Failed("The active, locally controlled battle hero is required.");

        var controller = mission.GetMissionBehavior<MissionMainAgentController>();
        if (controller == null)
            return Failed("The native player controller is unavailable.");

        switch (action)
        {
            case "dismount":
                if (agent.HasMount)
                    controller._autoDismountModeActive = true;
                return Report(action, player);
            case "crouch":
            case "stand":
                bool crouch = action == "crouch";
                if (agent.HasMount || agent.IsInWater() || (crouch && !agent.IsCrouchingAllowed()))
                    return Failed("The local hero cannot change stance here.");
                controller.AddOverrideControlsForFrame(crouch
                    ? MissionMainAgentController.OverrideMainAgentControlFlag.Crouch
                    : MissionMainAgentController.OverrideMainAgentControlFlag.Stand);
                return Report(action, player);
            default:
                return Failed("Unknown stance fixture action.");
        }
    }

    private static bool IsActiveHere(Agent agent, Mission mission) =>
        agent != null && agent.Mission == mission && agent.IsHuman && agent.IsActive();

    private bool Focus(Agent target)
    {
        if (!(ScreenManager.TopScreen is MissionScreen screen) || screen.CombatCamera == null ||
            (screen.CustomCamera != null && !ReferenceEquals(screen.CustomCamera, camera)))
            return false;

        ReleaseCamera();
        camera = Camera.CreateCamera();
        camera.FillParametersFrom(screen.CombatCamera);
        Vec3 look = target.LookDirection;
        look.z = 0f;
        look = look.LengthSquared > 0.01f ? look.NormalizedCopy() : Vec3.Forward;
        var side = new Vec3(-look.y, look.x, 0f);
        Vec3 center = target.Position + Vec3.Up;
        camera.LookAt(center + side * 3.5f + look * 1.25f + Vec3.Up * 0.45f, center, Vec3.Up);
        screen.CustomCamera = camera;
        cameraScreen = screen;
        return true;
    }

    private void ReleaseCamera()
    {
        if (camera == null) return;
        if (ReferenceEquals(ScreenManager.TopScreen, cameraScreen) &&
            ReferenceEquals(cameraScreen.CustomCamera, camera))
            cameraScreen.CustomCamera = null;
        camera.ReleaseCamera();
        camera = null;
        cameraScreen = null;
    }

    private static CoopCommandResult Report(string action, CoopAgentInfo info) =>
        new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            action,
            agentId = info?.AgentId,
            mounted = info?.Agent.HasMount,
            crouched = info?.Agent.CrouchMode,
            health = info?.Agent.Health,
            mainHand = info?.Agent.GetPrimaryWieldedItemIndex().ToString(),
        }));

    private static CoopCommandResult Failed(string message) =>
        new CoopCommandResult(false, message, "command_failed");
}
#endif
