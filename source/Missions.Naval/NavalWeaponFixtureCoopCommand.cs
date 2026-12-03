#if DEBUG
using Common.Commands;
using GameInterface.Services.MapEvents;
using HarmonyLib;
using Missions.Battles;
using NavalDLC.GauntletUI.MissionViews;
using NavalDLC.Missions.Objects;
using Newtonsoft.Json;
using System;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;

namespace Missions.Naval;

/// <summary>Runs one manually triggered ballista cycle and inspects the bolt on either client.</summary>
public sealed class NavalWeaponFixtureCoopCommand : ICoopCommand
{
    private const string Usage = "Usage: coop.debug.naval.weapon_fixture hold|reload|status <shipId-prefix>, focus <shipId-prefix> [side|wide], ready, or clear";

    public string Prefix => "coop.debug.naval";
    public string Name => "weapon_fixture";
    public string Description => Usage;
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("mode", "hold, reload, status, focus, ready or clear", true),
        new ExpectedArgs("ship", "Full ship id or unique prefix", false),
        new ExpectedArgs("view", "Optional focus framing: side or wide", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        var mission = Mission.Current;
        var controller = mission?.GetMissionBehavior<CoopBattleController>();
        if (controller == null || mission.GetMissionBehavior<CoopNavalBattleBehavior>() == null)
            return Failed("No active coop naval battle mission.");

        var fixture = mission.GetMissionBehavior<NavalWeaponEvidenceFixture>();
        if (args?.Count == 1 && args[0] == "clear")
        {
            fixture?.Clear();
            return new CoopCommandResult(true, "NAVAL_WEAPON_FIXTURE_CLEARED");
        }

        if (args?.Count == 1 && args[0] == "ready")
        {
            // Use the same input and availability checks as the naval order-of-battle view.
            var view = mission.GetMissionBehavior<MissionGauntletNavalOrderOfBattleView>();
            var orderOfBattle = view?._dataSource;
            if (orderOfBattle == null || mission.IsDeploymentFinished ||
                !NavalScenarioMissionLogic.IsReadyEnabled(view._isActive, orderOfBattle.IsAssignmentDirty, orderOfBattle.CanStartMission))
                return Failed("Naval deployment is waiting for Ready to become available.");

            orderOfBattle.ExecuteBeginMission();
            return new CoopCommandResult(true, "NAVAL_WEAPON_FIXTURE_READY");
        }

        bool wide = args?.Count == 3 && args[0] == "focus" && args[2] == "wide";
        bool side = args?.Count == 3 && args[0] == "focus" && args[2] == "side";
        if (!wide && !side && (args?.Count != 2 || !(args[0] is "status" or "hold" or "reload" or "focus")))
            return Failed(Usage);
        var registry = controller.MissionComponent.ShipRegistry;
        string error = NavalReswapCoopCommand.TryResolveShipId(registry.Ships.Select(ship => ship.ShipId), args[1], out var id);
        if (error != null) return Failed(error);
        if (!registry.TryGet(id, out var info) || info.Hull is not MissionShip hull || hull.ShipSiegeWeapon == null)
            return Failed("The selected hull has no ship weapon here.");

        var weapon = hull.ShipSiegeWeapon;
        bool simulated = info.CurrentAuthority == controller.Session.OwnControllerId &&
            SiegeMissionAuthorityGate.IsMachineSimulatedLocally(weapon.Id.Id);
        if ((args[0] is "hold" or "reload") && !simulated) return Failed("Run this on the weapon authority.");
        if (args[0] == "hold")
        {
            if (weapon.State != RangedSiegeWeapon.WeaponState.Idle || !weapon.WeaponNeedsClickToReload || weapon.PilotAgent == null)
                return Failed("Select a loaded, manned weapon that reloads on click.");

            fixture = GetOrAdd(mission, fixture);
            fixture.Hold(weapon);
        }
        else if (args[0] == "reload")
        {
            if (fixture?.HeldWeapon != weapon || weapon.State != RangedSiegeWeapon.WeaponState.WaitingAfterShooting)
                return Failed("The selected weapon is not waiting for the scripted reload click.");

            weapon.ManualReload();
        }
        else if (args[0] == "focus")
        {
            if (ScreenManager.TopScreen is not MissionScreen screen || screen.CombatCamera == null)
                return Failed("The mission camera is not ready.");

            fixture = GetOrAdd(mission, fixture);
            fixture.Focus(hull, weapon, screen, wide);
        }

        var pilot = weapon.PilotAgent;
        Guid? gunnerId = pilot != null && controller.MissionComponent.AgentRegistry.TryGetAgentInfo(pilot, out var gunner) ? gunner.AgentId : (Guid?)null;
        return new CoopCommandResult(true, "NAVAL_WEAPON_FIXTURE " + JsonConvert.SerializeObject(new
        {
            shipId = id, mode = args[0], authority = info.CurrentAuthority, simulated, state = weapon.State.ToString(),
            ammo = weapon.AmmoCount, gunnerId, loadedBoltVisible = NavalWeaponEvidenceFixture.BoltVisible(weapon),
        }));
    }

    private static NavalWeaponEvidenceFixture GetOrAdd(Mission mission, NavalWeaponEvidenceFixture fixture)
    {
        if (fixture != null) return fixture;
        fixture = new NavalWeaponEvidenceFixture();
        mission.AddMissionBehavior(fixture);
        return fixture;
    }

    private static CoopCommandResult Failed(string output) => new CoopCommandResult(false, output, "command_failed");
}

/// <summary>Suppresses the selected gunner's AI input and keeps the observing camera on the weapon.</summary>
internal sealed class NavalWeaponEvidenceFixture : MissionLogic
{
    private MissionShip viewedHull;
    private RangedSiegeWeapon viewedWeapon;
    private MissionScreen screen;
    private Camera camera;
    private Camera previousCamera;
    private bool wideView;
    internal RangedSiegeWeapon HeldWeapon { get; private set; }
    internal bool HoldAim { get; set; }

    internal void Hold(RangedSiegeWeapon weapon)
    {
        HeldWeapon = weapon;
        HoldAim = false;
    }

    internal void Focus(MissionShip hull, RangedSiegeWeapon weapon, MissionScreen missionScreen, bool wide)
    {
        viewedHull = hull;
        viewedWeapon = weapon;
        screen = missionScreen;
        wideView = wide;
        if (camera == null)
        {
            previousCamera = screen.CustomCamera;
            camera = Camera.CreateCamera();
        }

        camera.FillParametersFrom(screen.CombatCamera);
        UpdateCamera();
        screen.CustomCamera = camera;
    }

    public override void OnMissionTick(float dt)
    {
        if (camera != null && viewedHull.GameEntity.IsValid && viewedWeapon.GameEntity.IsValid) UpdateCamera();
    }

    private void UpdateCamera()
    {
        var forward = viewedHull.GlobalFrame.rotation.f;
        forward = new Vec3(forward.x, forward.y, 0f).NormalizedCopy();
        var side = new Vec3(forward.y, -forward.x, 0f);
        // The pilot station remains on deck through all the weapon's animation phases.
        var station = viewedWeapon.PilotAgent?.Position ?? viewedWeapon.PilotStandingPoint.GameEntity.GlobalPosition;
        var target = station + forward * 1.0f + Vec3.Up * 1.3f;
        var eye = target + side * 4.5f - forward * 1.0f + Vec3.Up * 3.1f;
        if (wideView)
        {
            target = viewedHull.GlobalFrame.origin + Vec3.Up * 3f;
            eye = target + side * 15f + Vec3.Up * 10f;
        }

        camera.LookAt(eye, target, Vec3.Up);
    }

    internal void Clear()
    {
        HeldWeapon = null;
        HoldAim = false;
        if (camera == null) return;
        if (ReferenceEquals(screen.CustomCamera, camera)) screen.CustomCamera = previousCamera;
        camera.ReleaseCamera();
        camera = null;
        previousCamera = null;
        screen = null;
        viewedHull = null;
        viewedWeapon = null;
    }

    public override void OnEndMissionInternal()
    {
        Clear();
        base.OnEndMissionInternal();
    }

    internal static bool? BoltVisible(RangedSiegeWeapon weapon)
    {
        var bolt = weapon.Projectile;
        return bolt != null && bolt.GameEntity.IsValid ? (bool?)bolt.GameEntity.GetVisibilityExcludeParents() : null;
    }

    internal static bool ReceivesAiInput(RangedSiegeWeapon weapon) =>
        Mission.Current?.GetMissionBehavior<NavalWeaponEvidenceFixture>()?.HeldWeapon != weapon;
}

/// <summary>Leaves the selected gunner seated while the script supplies fire and reload input.</summary>
[HarmonyPatch(typeof(RangedSiegeWeapon), nameof(RangedSiegeWeapon.AiRequestsShoot))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal static class NavalWeaponEvidenceAiShootPatch
{
    private static bool Prefix(RangedSiegeWeapon __instance) => NavalWeaponEvidenceFixture.ReceivesAiInput(__instance);
}

/// <summary>Lets the release finish before the script clicks to reload.</summary>
[HarmonyPatch(typeof(RangedSiegeWeapon), nameof(RangedSiegeWeapon.AiRequestsManualReload))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal static class NavalWeaponEvidenceAiReloadPatch
{
    private static bool Prefix(RangedSiegeWeapon __instance) => NavalWeaponEvidenceFixture.ReceivesAiInput(__instance);
}

/// <summary>Holds the scripted aim steady after the fire command points the weapon.</summary>
[HarmonyPatch(typeof(RangedSiegeWeapon), nameof(RangedSiegeWeapon.GiveExactInput))]
[HarmonyPatchCategory(NavalMissionModule.PatchCategory)]
internal static class NavalWeaponEvidenceAimPatch
{
    private static bool Prefix(RangedSiegeWeapon __instance)
    {
        var fixture = Mission.Current?.GetMissionBehavior<NavalWeaponEvidenceFixture>();
        return fixture?.HeldWeapon != __instance || !fixture.HoldAim;
    }
}
#endif
