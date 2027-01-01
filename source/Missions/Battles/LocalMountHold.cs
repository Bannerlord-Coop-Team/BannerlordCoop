using Common.Logging;
using Missions.Agents.Extensions;
using Serilog;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;

namespace Missions.Battles;

/// <summary>Holds the local player's horse still from Start Battle until the player first moves it.</summary>
public interface ILocalMountHold
{
    /// <summary>[Game thread] Clears the hero's leftover movement and starts holding its horse, if it rides one.</summary>
    void Begin();

    /// <summary>[Game thread] Keeps holding, or releases once any release rule applies.</summary>
    void Tick();

    /// <summary>Releases the horse, if held, so it is never left paused.</summary>
    void End();
}

/// <inheritdoc cref="ILocalMountHold"/>
public class LocalMountHold : ILocalMountHold
{
    // Players' idle horses were seen sidestepping from Start Battle after a hosting leader returned before Ready,
    // and a paused horse stayed still. The cause is not known yet.
    private static readonly ILogger Logger = LogManager.GetLogger<LocalMountHold>();

    // Vanilla ControlTick ignores axis values below this.
    private const float AxisDeadZone = 0.2f;

    private Agent hero;
    private Agent mount;

    public void Begin()
    {
        End();
        var main = Mission.Current?.MainAgent;
        if (!main.IsLive() || !main.MountAgent.IsLive()) return;
        hero = main;
        mount = main.MountAgent;
        hero.MovementInputVector = Vec2.Zero;
        hero.SetFormationFrameDisabled();
        mount.SetIsAIPaused(true);
    }

    public void Tick()
    {
        if (mount == null) return;
        var mission = Mission.Current;
        bool missionLive = mission != null && !mission.MissionEnded && !mission.IsMissionEnding;
        bool heroIsMain = missionLive && ReferenceEquals(mission.MainAgent, hero) && hero.IsLive();
        string reason = ReleaseReason(missionLive, heroIsMain,
            heroIsMain && hero.Controller == AgentControllerType.Player,
            heroIsMain && ReferenceEquals(hero.MountAgent, mount) && mount.IsLive(),
            missionLive && HasDeviceMovementInput(mission));
        if (reason != null)
        {
            Logger.Debug("[BattleSync] Released the local horse hold: {Reason}", reason);
            End();
            return;
        }
        // Something else may wake the horse while the player waits.
        mount.SetIsAIPaused(true);
    }

    public void End()
    {
        var held = mount;
        hero = null;
        mount = null;
        if (held.IsLive()) held.SetIsAIPaused(false);
    }

    // Only a real key or stick counts: the agent's own input vector was seen nonzero with no one at the controls.
    private static bool HasDeviceMovementInput(Mission mission)
    {
        var input = mission.GetMissionBehavior<MissionMainAgentController>()?.Input;
        if (input == null) return false;
        return Math.Abs(input.GetGameKeyAxis("MovementAxisX")) >= AxisDeadZone
            || Math.Abs(input.GetGameKeyAxis("MovementAxisY")) >= AxisDeadZone;
    }

    // Why the hold ends, or null while the live mission's main agent is still our idle, Player-controlled hero on that horse.
    internal static string ReleaseReason(bool missionLive, bool heroIsMain, bool playerControlled, bool onHeldHorse,
        bool hasDeviceMovementInput)
    {
        if (!missionLive) return "mission ended";
        if (!heroIsMain) return "hero replaced";
        if (!playerControlled) return "hero not player controlled";
        if (!onHeldHorse) return "hero left the horse";
        return hasDeviceMovementInput ? "player input" : null;
    }
}
