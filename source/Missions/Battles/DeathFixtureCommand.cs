#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Common.Commands;
using GameInterface.Registry.Auto;
using GameInterface.Services.MapEvents.TroopSupply;
using HarmonyLib;
using Missions.Agents.Packets;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.GauntletUI.Mission.Singleplayer;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.MountAndBlade.ViewModelCollection.HUD.KillFeed.General;
using TaleWorlds.MountAndBlade.ViewModelCollection.HUD.KillFeed.Personal;
using TaleWorlds.ObjectSystem;
using TaleWorlds.ScreenSystem;

namespace Missions.Battles;

/// <summary>Stages and measures a credited native battle death.</summary>
internal sealed class DeathFixtureCommand : ICoopCommand
{
    internal const string PatchCategory = "CoopDeathFixture";

    public string Prefix => "coop.debug.battle";
    public string Name => "death_fixture";
    public string Description => "Stages or measures a routed death in the isolated battle fixture.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } =
    {
        new ExpectedArgs("action", "Choose a victim, watch the exchange or read the result."),
        new ExpectedArgs("target", "Target kind or network ID.", false),
        new ExpectedArgs("attacker", "The attacker's network ID.", false),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        Mission mission = Mission.Current;
        var controller = mission?.GetMissionBehavior<CoopMissionController>();
        var registry = controller?.MissionComponent.AgentRegistry;
        if (registry == null || mission.Mode != MissionMode.Battle)
            return Fail("The battle must be through deployment.");

        switch (args[0])
        {
            case "choose" when args.Count == 2:
                return Choose(mission, registry, args[1]);

            case "watch" when args.Count == 3:
                if (!TryFind(registry, args[1], out var watched) || !TryFind(registry, args[2], out var source))
                    return Fail("The victim and attacker need to be active and registered.");
                var probe = mission.GetMissionBehavior<DeathProbe>();
                if (probe == null)
                {
                    probe = new DeathProbe();
                    mission.AddMissionBehavior(probe);
                }
                probe.Watch(watched, source);
                return Reply(new { victim = watched.Index, attacker = source.Index });

            case "report" when args.Count == 1:
                var report = mission.GetMissionBehavior<DeathProbe>();
                return report != null ? Reply(report.Snapshot()) : Fail("No watched death in this mission.");

            default:
                return Fail("Unknown death fixture arguments.");
        }
    }

    internal static bool IsRoutedAction(string action)
    {
        if (action == "death-hold") return true;
        if (string.IsNullOrEmpty(action)) return false;

        string[] parts = action.Split('/');
        if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "D", out Guid targetId) || targetId == Guid.Empty)
            return false;

        return ((parts[0] == "death-arm" || parts[0] == "death-freeze" || parts[0] == "death-stage-mount") && parts.Length == 2)
            || (parts[0] == "death-hit" && parts.Length == 3 && (parts[2] == "cut" || parts[2] == "blunt"));
    }

    // Only the server's fixture request reaches this entry point.
    internal static CoopCommandResult ApplyRoutedAction(Mission mission, string action)
    {
        var registry = mission.GetMissionBehavior<CoopMissionController>()?.MissionComponent.AgentRegistry;
        if (registry == null || mission.Mode != MissionMode.Battle)
            return Fail("The battle must be through deployment.");

        if (action == "death-hold")
        {
            var agents = mission.Agents
                .Where(agent => agent.IsActive() && registry.IsLocallyControlled(agent))
                .Where(agent => agent.Controller != AgentControllerType.Player &&
                    !ReferenceEquals(agent, mission.MainAgent) &&
                    (!agent.IsMount || !ReferenceEquals(agent.RiderAgent, mission.MainAgent)))
                .ToArray();
            foreach (var formation in agents.Select(agent => agent.Formation).OfType<Formation>().Distinct())
                formation.SetMovementOrder(MovementOrder.MovementOrderStop);
            foreach (var agent in agents)
                HoldMovement(agent);

            mission.DisableDying = false;
            return Reply(new { held = agents.Length, movementBrake = true });
        }

        string[] parts = action.Split('/');
        if (!TryFind(registry, parts[1], out var target))
            return Fail("The victim must still be active and registered.");

        if (parts[0] == "death-stage-mount")
            return StageMountedVictim(mission, registry, target);

        if (parts[0] == "death-freeze")
        {
            if (!registry.IsLocallyControlled(target))
                return Fail("Freeze must run on the selected actor's current authority.");
            if (target.Controller == AgentControllerType.Player)
            {
                var input = mission.GetMissionBehavior<MissionMainAgentController>();
                if (!ReferenceEquals(target, mission.MainAgent) || target.HasMount || input == null)
                    return Fail("The selected attacker must be the local hero on foot.");
                input.IsDisabled = true;
            }
            HoldMovement(target);
            return Reply(new
            {
                frozen = parts[1],
                controller = target.Controller.ToString(),
                maximumSpeed = target.GetMaximumSpeedLimit(),
            });
        }

        if (parts[0] == "death-arm")
        {
            var probe = mission.GetMissionBehavior<DeathProbe>();
            if (probe?.Watching(target) != true || !target.IsHuman || !registry.IsLocallyControlled(target))
                return Fail("The victim's authority must watch the selected human before arming the cut.");
            probe.ArmKilled();
            return Reply(new { armed = target.Index });
        }

        if (Agent.Main?.IsActive() != true)
            return Fail("The player agent must still be active.");
        return Hit(target, parts[2]);
    }

    private static void HoldMovement(Agent agent)
    {
        if (agent.Controller != AgentControllerType.Player)
        {
            agent.SetIsAIPaused(true);
            // A human with no controller is treated as a puppet when a blow reaches its owner.
            if (!agent.IsHuman)
                agent.Controller = AgentControllerType.None;
            agent.SetFormationFrameDisabled();
            agent.SetScriptedFlags(Agent.AIScriptedFrameFlags.None);
        }
        agent.ClearTargetFrame();
        agent.SetMaximumSpeedLimit(0f, isMultiplier: false);
        Missions.Agents.Packets.AgentData.ApplyLocomotionMovementFlags(agent, 0);
        Missions.Agents.Packets.AgentData.ApplyMovementInput(agent, Vec2.Zero);
    }

    private static CoopCommandResult Choose(Mission mission, INetworkAgentRegistry registry, string kind)
    {
        Agent attacker = Agent.Main;
        if (attacker?.IsActive() != true || !registry.TryGetAgentInfo(attacker, out var source))
            return Fail("The player agent must be active and registered.");
        Agent victim = mission.Agents
            .Where(a => a.IsActive() && a.Health > 0f && registry.TryGetAgentInfo(a, out _))
            .Where(a => kind == "mount"
                ? a.IsMount && a.RiderAgent?.Team?.IsEnemyOf(attacker.Team) == true
                : a.IsHuman && a.Character?.StringId == "imperial_legionary" && a.Team?.IsEnemyOf(attacker.Team) == true)
            .OrderBy(a => (a.Position - attacker.Position).LengthSquared)
            .FirstOrDefault();
        if (victim == null || !registry.TryGetAgentInfo(victim, out var found))
            return Fail("No registered enemy of the requested kind.");
        return Reply(new
        {
            victim = found.AgentId,
            attacker = source.AgentId,
            authority = found.CurrentAuthority,
            sourceAuthority = source.CurrentAuthority,
            victimName = victim.Name,
            attackerName = attacker.Name,
            victimHealth = victim.Health,
        });
    }

    private static CoopCommandResult StageMountedVictim(Mission mission, INetworkAgentRegistry registry, Agent attacker)
    {
        if (mission.GetMissionBehavior<CoopBattleController>()?.Session.IsLocalHost != true ||
            attacker.Team == null || !registry.TryGetAgentInfo(attacker, out var source))
            return Fail("Stage the fixture mount on the battle authority with a registered attacker.");

        const int fixtureSeed = int.MaxValue - 5041;
        Agent rider = mission.Agents.FirstOrDefault(agent =>
            agent.Origin is DebugReplicationFixtureAgentOrigin staged && staged.UniqueSeed == fixtureSeed);
        if (rider == null)
        {
            Agent template = mission.Agents
                .Where(agent => agent.IsActive() && registry.IsLocallyControlled(agent) &&
                    agent.Character is CharacterObject troop && troop.StringId == "imperial_equite" &&
                    agent.Origin is CoopAgentOrigin origin && origin.Party != null &&
                    agent.Team?.IsEnemyOf(attacker.Team) == true)
                .OrderBy(agent => agent.Index)
                .FirstOrDefault();
            ItemObject palfrey = MBObjectManager.Instance.GetObject<ItemObject>("empire_horse");
            if (template == null || palfrey?.HorseComponent?.IsRideable != true)
                return Fail("The enemy Imperial Equite origin and Midlands Palfrey are required.");
            if (!TryGetMountedFixturePosition(mission, attacker, out Vec3 position))
                return Fail("No clear ground for the fixture horse near the attacker.");

            var sourceOrigin = (CoopAgentOrigin)template.Origin;
            var character = (CharacterObject)template.Character;
            var origin = new DebugReplicationFixtureAgentOrigin(character, sourceOrigin.Party,
                sourceOrigin.Rank, sourceOrigin.Banner, new UniqueTroopDescriptor(fixtureSeed));
            var equipment = new Equipment(template.SpawnEquipment);
            equipment[EquipmentIndex.Horse] = new EquipmentElement(palfrey);
            var build = new AgentBuildData(character)
                .TroopOrigin(origin).Team(template.Team).Controller(AgentControllerType.None)
                .InitialPosition(position).InitialDirection(Vec2.Forward)
                .BodyProperties(template.BodyPropertiesValue)
                .ClothingColor1(origin.FactionColor).ClothingColor2(origin.FactionColor2);
            using (new TransientEquipmentSyncScope())
                rider = mission.SpawnAgent(build, agentSpawnEquipment: equipment);
            rider?.FadeIn();
        }

        Agent mount = rider?.MountAgent;
        if (rider?.IsActive() != true || mount?.IsActive() != true ||
            !registry.IsLocallyControlled(rider) || !registry.IsLocallyControlled(mount) ||
            !registry.TryGetAgentInfo(rider, out var riderInfo) || !registry.TryGetAgentInfo(mount, out var horseInfo))
            return Fail("The spawned rider and horse must both be active and registered.");
        HoldMovement(rider);
        HoldMovement(mount);
        return Reply(new
        {
            victim = horseInfo.AgentId,
            rider = riderInfo.AgentId,
            attacker = source.AgentId,
            authority = horseInfo.CurrentAuthority,
            sourceAuthority = source.CurrentAuthority,
            victimName = mount.Name,
            attackerName = attacker.Name,
            victimHealth = mount.Health,
        });
    }

    private static bool TryGetMountedFixturePosition(Mission mission, Agent attacker, out Vec3 position)
    {
        Vec3 anchor = attacker.Position;
        var offsets = new[] { new Vec3(10f, 0f, 0f), new Vec3(-10f, 0f, 0f),
            new Vec3(0f, 10f, 0f), new Vec3(0f, -10f, 0f), new Vec3(14f, 0f, 0f) };
        foreach (Vec3 offset in offsets)
        {
            Vec3 candidate = anchor + offset;
            float ground = mission.Scene.GetGroundHeightAtPosition(candidate);
            if (Math.Abs(ground - anchor.z) <= 3f && !mission.Agents.Any(agent =>
                agent.IsActive() && (agent.Position - candidate).AsVec2.LengthSquared < 16f))
            {
                candidate.z = ground;
                position = candidate;
                return true;
            }
        }
        position = default;
        return false;
    }

    private static CoopCommandResult Hit(Agent target, string damageType)
    {
        Agent attacker = Agent.Main;
        Team targetTeam = target.IsMount ? target.RiderAgent?.Team : target.Team;
        if (targetTeam?.IsEnemyOf(attacker.Team) != true || (damageType != "cut" && damageType != "blunt"))
            return Fail("Use cut or blunt on an active enemy.");
        bool blunt = damageType == "blunt";
        var blow = new Blow(attacker.Index)
        {
            InflictedDamage = (int)Math.Ceiling(target.HealthLimit) + 10,
            DamageType = blunt ? DamageTypes.Blunt : DamageTypes.Cut,
            VictimBodyPart = blunt ? BoneBodyPartType.Chest : BoneBodyPartType.Head,
            GlobalPosition = target.Position + Vec3.Up,
            BaseMagnitude = 20f,
            DamageCalculated = true,
            BlowFlag = BlowFlags.NoSound,
        };
        blow.WeaponRecord.AffectorWeaponSlotOrMissileIndex = -1;
        target.RegisterBlow(blow, default);
        return Reply(new { triggered = true, hit = blow.InflictedDamage, part = blow.VictimBodyPart.ToString() });
    }

    private static bool TryFind(INetworkAgentRegistry registry, string id, out Agent agent)
    {
        agent = null;
        if (!Guid.TryParse(id, out var guid) || !registry.TryGetAgentInfo(guid, out var info))
            return false;
        agent = info.Agent;
        return agent?.IsActive() == true;
    }

    private static CoopCommandResult Reply(object value) => new CoopCommandResult(true,
        "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(value));

    private static CoopCommandResult Fail(string reason) => new CoopCommandResult(false, reason, "command_failed");
}

/// <summary>Tracks the chosen victim through native removal, ragdoll and kill-feed updates.</summary>
internal sealed class DeathProbe : MissionBehavior
{
    private readonly Stopwatch watch = new Stopwatch();
    private readonly List<object> ragdolls = new List<object>();
    private readonly List<object> removals = new List<object>();
    private readonly List<object> personalFeed = new List<object>();
    private readonly List<object> generalFeed = new List<object>();
    private Agent victim;
    private Agent attacker;
    private Camera camera;
    private MissionScreen cameraScreen;
    private RagdollState? lastRagdoll;
    private int killCountBefore;
    private int killCountAtRemoval;
    private bool forceKilled;
    private DateTime startedUtc;

    internal static DeathProbe Current => Mission.Current?.GetMissionBehavior<DeathProbe>();
    public override MissionBehaviorType BehaviorType => MissionBehaviorType.Other;
    internal bool Watching(Agent agent) => agent != null && ReferenceEquals(victim, agent);
    internal bool ForceKilled(Agent agent) => forceKilled && Watching(agent);
    internal void ArmKilled() => forceKilled = true;

    internal void Watch(Agent target, Agent source)
    {
        ReleaseCamera();
        victim = target;
        attacker = source;
        forceKilled = false;
        killCountBefore = source.KillCount;
        killCountAtRemoval = killCountBefore;
        ragdolls.Clear();
        lastRagdoll = null;
        removals.Clear();
        personalFeed.Clear();
        generalFeed.Clear();
        startedUtc = DateTime.UtcNow;
        watch.Restart();
        cameraScreen = ScreenManager.TopScreen as MissionScreen;
        if (cameraScreen == null || cameraScreen.CombatCamera == null)
            throw new InvalidOperationException("The battle screen does not have a camera.");
        camera = Camera.CreateCamera();
        camera.FillParametersFrom(cameraScreen.CombatCamera);
        Vec3 centre = target.Position + Vec3.Up;
        Vec3 facing = target.LookDirection;
        facing.z = 0;
        if (facing.LengthSquared < 0.1f) facing = Vec3.Forward;
        Vec3 side = new Vec3(facing.y, -facing.x, 0);
        camera.LookAt(centre + (facing * 4f) + (side * 4f) + (Vec3.Up * 1.6f), centre, Vec3.Up);
        cameraScreen.CustomCamera = camera;
    }

    public override void OnPreDisplayMissionTick(float dt)
    {
        if (ReferenceEquals(victim, null)) return;

        var visuals = victim.AgentVisuals;
        var skeleton = visuals != null && visuals.IsValid() ? visuals.GetSkeleton() : null;
        var state = skeleton?.GetCurrentRagdollState();
        if (!state.HasValue || state == lastRagdoll) return;

        lastRagdoll = state;
        ragdolls.Add(new
        {
            ms = watch.Elapsed.TotalMilliseconds,
            state = state.Value.ToString(),
            fading = victim.IsFadingOut(),
        });
    }

    public override void OnEarlyAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
    {
        if (!Watching(affectedAgent)) return;
        killCountAtRemoval = attacker?.KillCount ?? -1;
        forceKilled = false;
        removals.Add(new
        {
            ms = watch.Elapsed.TotalMilliseconds,
            state = agentState.ToString(),
            affector = affectorAgent?.Index,
            damage = blow.InflictedDamage,
            headshot = blow.IsHeadShot(),
            valid = blow.IsValid,
            deathAction = blow.DeathAction,
            reaction = blow.DeathAction >= 0 ? AgentActionData.GetActionNameWithCode(blow.DeathAction) : "act_none",
        });
    }

    public override void OnAgentDeleted(Agent affectedAgent)
    {
        if (ReferenceEquals(victim, affectedAgent)) victim = null;
        if (ReferenceEquals(attacker, affectedAgent)) attacker = null;
    }

    public override void OnEndMission()
    {
        ReleaseCamera();
        base.OnEndMission();
    }

    internal void Personal(int damage, bool mount, bool headshot, bool wounded) =>
        personalFeed.Add(new { damage, mount, headshot, wounded });

    internal void General(Agent affector, bool headshot) =>
        generalFeed.Add(new { affector = affector?.Index, headshot });

    internal object Snapshot() => new
    {
        startedUtc, killCountBefore, killCountAtRemoval, ragdolls, removals, personalFeed, generalFeed,
    };

    private void ReleaseCamera()
    {
        if (camera == null) return;
        if (cameraScreen != null && ReferenceEquals(cameraScreen.CustomCamera, camera))
            cameraScreen.CustomCamera = null;
        camera.ReleaseCamera();
        camera = null;
        cameraScreen = null;
    }
}

/// <summary>Pins the cut cases on the victim's authority so each build records the same casualty.</summary>
[HarmonyPatchCategory(DeathFixtureCommand.PatchCategory)]
[HarmonyPatch(typeof(Mission), "GetAgentState",
    new[] { typeof(Agent), typeof(Agent), typeof(DamageTypes), typeof(WeaponFlags) })]
internal static class ForceFixtureKilled
{
    private static void Postfix(Agent agent, ref AgentState __result)
    {
        if (DeathProbe.Current?.ForceKilled(agent) == true)
            __result = AgentState.Killed;
    }
}

/// <summary>Scopes personal feed observations to the selected victim's real removal callback.</summary>
[HarmonyPatchCategory(DeathFixtureCommand.PatchCategory)]
[HarmonyPatch(typeof(MissionGauntletKillNotificationSingleplayerUIHandler),
    nameof(MissionGauntletKillNotificationSingleplayerUIHandler.OnAgentRemoved))]
internal static class ObservePersonalKillFeed
{
    [ThreadStatic]
    internal static DeathProbe Current;

    private static void Prefix(Agent affectedAgent, out DeathProbe __state)
    {
        __state = Current;
        var probe = DeathProbe.Current;
        Current = probe?.Watching(affectedAgent) == true ? probe : null;
    }

    private static void Finalizer(DeathProbe __state) => Current = __state;
}

/// <summary>Records the general notification created for the watched victim.</summary>
[HarmonyPatchCategory(DeathFixtureCommand.PatchCategory)]
[HarmonyPatch(typeof(SPGeneralKillNotificationItemVM), MethodType.Constructor,
    typeof(Agent), typeof(Agent), typeof(bool), typeof(bool), typeof(bool), typeof(Action<SPGeneralKillNotificationItemVM>))]
internal static class ObserveGeneralFeedEntry
{
    private static void Postfix(Agent affectedAgent, Agent affectorAgent, bool isHeadshot)
    {
        var probe = DeathProbe.Current;
        if (probe?.Watching(affectedAgent) == true)
            probe.General(affectorAgent, isHeadshot);
    }
}

/// <summary>Records the personal kill or wound notification created during the watched removal.</summary>
[HarmonyPatchCategory(DeathFixtureCommand.PatchCategory)]
[HarmonyPatch(typeof(SPPersonalKillNotificationItemVM), MethodType.Constructor,
    typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(string), typeof(bool), typeof(Action<SPPersonalKillNotificationItemVM>))]
internal static class ObservePersonalFeedEntry
{
    private static void Postfix(int damageAmount, bool isMountDamage, bool isHeadshot, bool isUnconscious) =>
        ObservePersonalKillFeed.Current?.Personal(damageAmount, isMountDamage, isHeadshot, isUnconscious);
}

#endif
