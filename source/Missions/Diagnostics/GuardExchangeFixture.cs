#if DEBUG
using Common.Commands;
using Missions.Agents.Packets;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;

namespace Missions.Diagnostics;

/// <summary>Drives the local player in a two-client guard exchange and reads the resulting contact.</summary>
public sealed class GuardExchangeCoopCommand : ICoopCommand
{
    private readonly INetworkAgentRegistry agents;

    public GuardExchangeCoopCommand(INetworkAgentRegistry agents) => this.agents = agents;

    public string Prefix => "coop.debug.battle";
    public string Name => "guard_fixture";
    public string Description => "Runs or inspects the two-client guard fixture in the current mission.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "prepare, place, hold, strike, move, release, dismount, state or restore."),
        new ExpectedArgs("first", "Attacker id, world X, direction or horizontal movement.", false),
        new ExpectedArgs("second", "Defender id, world Y, windup seconds or forward movement.", false),
        new ExpectedArgs("third", "shield or weapon in prepare, or world Z in place.", false),
        new ExpectedArgs("fourth", "Separation in place.", false)
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        Mission mission = Mission.Current;
        if (mission == null || mission.MissionEnded)
            return Failed("An active mission is required.");
        var fixture = mission.GetMissionBehavior<GuardExchangeFixture>();
        if (args[0] == "prepare" && args.Count == 4)
            return Prepare(mission, fixture, args[1], args[2], args[3]);
        if (fixture == null)
            return Failed("Prepare the guard fixture in this mission first.");

        bool applied = false;
        switch (args[0])
        {
            case "place" when args.Count == 5 && TryNumber(args[1], out float x)
                && TryNumber(args[2], out float y) && TryNumber(args[3], out float z)
                && TryNumber(args[4], out float separation) && separation >= 0.5f && separation <= 6f:
                fixture.Place(new Vec3(x, y, z), separation);
                applied = true;
                break;
            case "hold" when args.Count == 2:
                applied = fixture.Hold(args[1]);
                break;
            case "strike" when args.Count == 3 && TryNumber(args[2], out float seconds)
                && seconds >= 0.2f && seconds <= 2f:
                applied = fixture.Strike(args[1], seconds);
                break;
            case "move" when args.Count == 3 && TryNumber(args[1], out float horizontal)
                && TryNumber(args[2], out float forward) && Math.Abs(horizontal) <= 1f && Math.Abs(forward) <= 1f:
                fixture.Movement = new Vec2(horizontal, forward);
                applied = true;
                break;
            case "release" when args.Count == 1:
                fixture.Release();
                applied = true;
                break;
            case "dismount" when args.Count == 1:
                fixture.RequestDismount();
                applied = true;
                break;
            case "state" when args.Count == 1:
                return Succeeded(fixture.Snapshot());
            case "restore" when args.Count == 1:
                mission.RemoveMissionBehavior(fixture);
                return new CoopCommandResult(true, "Guard fixture restored.");
        }

        return applied ? Succeeded(fixture.Snapshot()) : Failed("Invalid parameters or action for this fixture role.");
    }

    private CoopCommandResult Prepare(Mission mission, GuardExchangeFixture existing,
        string attackerId, string defenderId, string equipment)
    {
        if (existing != null)
            return Failed("Restore the current guard fixture first.");
        if (equipment != "shield" && equipment != "weapon")
            return Failed("Choose shield or weapon guard.");
        if (!TryGetAgent(attackerId, mission, out Agent attacker)
            || !TryGetAgent(defenderId, mission, out Agent defender)
            || attacker == defender || (Agent.Main != attacker && Agent.Main != defender)
            || !agents.IsLocallyControlled(Agent.Main))
        {
            return Failed("Both registered combatants and the local player are required.");
        }

        var controller = mission.GetMissionBehavior<MissionMainAgentController>();
        if (controller == null || !attacker.CombatActionsEnabled || !defender.CombatActionsEnabled)
            return Failed("Both combatants must be able to fight in the active mission.");
        if (!attacker.IsEnemyOf(defender))
            return Failed("The combatants must be on opposing teams.");

        Agent local = Agent.Main;
        EquipmentIndex melee = FindWeapon(local, shield: false);
        EquipmentIndex desiredOffHand = local == defender && equipment == "shield"
            ? FindWeapon(local, shield: true) : EquipmentIndex.None;
        if (melee == EquipmentIndex.None
            || (local == defender && equipment == "shield" && desiredOffHand == EquipmentIndex.None))
        {
            return Failed("The local agent needs the requested gear in its existing loadout.");
        }

        var fixture = new GuardExchangeFixture(attacker, defender, local, controller);
        mission.AddMissionBehavior(fixture);
        fixture.Prepare(melee, desiredOffHand);
        return Succeeded(fixture.Snapshot());
    }

    private bool TryGetAgent(string id, Mission mission, out Agent agent)
    {
        agent = null;
        if (!Guid.TryParse(id, out Guid networkId) || !agents.TryGetAgentInfo(networkId, out var info))
            return false;
        agent = info.Agent;
        return agent != null && agent.Mission == mission && agent.IsHuman && agent.IsActive();
    }

    private static EquipmentIndex FindWeapon(Agent agent, bool shield)
    {
        for (var slot = EquipmentIndex.WeaponItemBeginSlot; slot < EquipmentIndex.NumAllWeaponSlots; slot++)
        {
            MissionWeapon weapon = agent.Equipment[slot];
            if (weapon.IsEmpty) continue;
            if (shield ? weapon.IsShield() : !weapon.IsShield() && weapon.CurrentUsageItem?.IsMeleeWeapon == true)
                return slot;
        }

        return EquipmentIndex.None;
    }

    private static bool TryNumber(string value, out float result) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
        && !float.IsNaN(result) && !float.IsInfinity(result);

    private static CoopCommandResult Succeeded(object state) =>
        new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(state));

    private static CoopCommandResult Failed(string message) => new CoopCommandResult(false, message);
}

/// <summary>Feeds development-only input to a live combatant and records genuine melee contacts.</summary>
internal sealed class GuardExchangeFixture : MissionLogic
{
    private const int MaximumContacts = 32;
    private readonly Agent attacker;
    private readonly Agent defender;
    private readonly Agent local;
    private readonly MissionMainAgentController controller;
    private readonly bool controllerWasDisabled;
    private readonly EquipmentIndex mainHand;
    private readonly EquipmentIndex offHand;
    private readonly int mainHandUsage;
    private readonly List<object> contacts = new List<object>();
    private readonly List<object> guardChanges = new List<object>();
    private Agent.MovementControlFlag input;
    private float releaseAt;
    private bool dismount;
    private bool restored;
    private int contactCount;
    private Agent.GuardMode lastGuard = Agent.GuardMode.None;
    private Agent.GuardMode lastPresentation = Agent.GuardMode.None;

    public GuardExchangeFixture(Agent attacker, Agent defender, Agent local, MissionMainAgentController controller)
    {
        this.attacker = attacker;
        this.defender = defender;
        this.local = local;
        this.controller = controller;
        controllerWasDisabled = controller.IsDisabled;
        mainHand = local.GetPrimaryWieldedItemIndex();
        offHand = local.GetOffhandWieldedItemIndex();
        mainHandUsage = mainHand == EquipmentIndex.None ? 0 : local.Equipment[mainHand].CurrentUsageIndex;
    }

    public Vec2 Movement { get; set; }

    public void Prepare(EquipmentIndex melee, EquipmentIndex desiredOffHand)
    {
        int usage = local.Equipment[melee].CurrentUsageIndex;
        local.SetWieldedItemIndexAsClient(Agent.HandIndex.MainHand, melee, true, false, usage);
        local.SetWieldedItemIndexAsClient(Agent.HandIndex.OffHand, desiredOffHand, true, false, usage);
        controller.IsDisabled = true;
    }

    public void Place(Vec3 center, float separation)
    {
        center.x += local == attacker ? -0.5f * separation : 0.5f * separation;
        local.TeleportToPosition(center);
    }

    public bool Hold(string direction)
    {
        if (local != defender) return false;
        Agent.MovementControlFlag flag = direction switch
        {
            "left" => Agent.MovementControlFlag.DefendLeft,
            "right" => Agent.MovementControlFlag.DefendRight,
            "up" => Agent.MovementControlFlag.DefendUp,
            "down" => Agent.MovementControlFlag.DefendDown,
            _ => Agent.MovementControlFlag.None
        };
        if (flag == Agent.MovementControlFlag.None) return false;

        input = flag | Agent.MovementControlFlag.DefendBlock;
        return true;
    }

    public bool Strike(string direction, float windup)
    {
        if (local != attacker) return false;
        Agent.MovementControlFlag flag = direction switch
        {
            "left" => Agent.MovementControlFlag.AttackLeft,
            "right" => Agent.MovementControlFlag.AttackRight,
            "up" => Agent.MovementControlFlag.AttackUp,
            "down" => Agent.MovementControlFlag.AttackDown,
            _ => Agent.MovementControlFlag.None
        };
        if (flag == Agent.MovementControlFlag.None) return false;

        input = flag;
        releaseAt = Mission.CurrentTime + windup;
        return true;
    }

    public void Release() => input = Agent.MovementControlFlag.None;
    public void RequestDismount() => dismount = true;

    public override void OnPreMissionTick(float dt) => ApplyInput();
    public override void OnMissionTick(float dt) => ApplyInput();

    public override void OnPreDisplayMissionTick(float dt)
    {
        if (!defender.IsActive() || guardChanges.Count == MaximumContacts) return;
        Agent.GuardMode guard = defender.CurrentGuardMode;
        Agent.GuardMode presentation = AgentActionData.ObserveDefendingAction(defender, new AgentActionData.ActionChannels(defender)).Mode;
        if (guard == lastGuard && presentation == lastPresentation) return;

        lastGuard = guard;
        lastPresentation = presentation;
        guardChanges.Add(new { utc = DateTime.UtcNow, guard = guard.ToString(), presentation = presentation.ToString() });
    }

    private void ApplyInput()
    {
        if (Mission.MainAgent != local || !local.IsActive()) return;
        if (local == attacker && Mission.CurrentTime >= releaseAt) Release();

        Agent other = local == attacker ? defender : attacker;
        if (other.IsActive())
        {
            Vec3 aim = other.Position - local.Position;
            aim.z = other.HasMount == local.HasMount ? 0f : other.HasMount ? 0.7f : -0.7f;
            if (aim.LengthSquared > 0.001f)
                local.LookDirection = aim.NormalizedCopy();
        }

        local.MovementInputVector = Movement;
        local.MovementFlags = input;
        local.EventControlFlags = dismount && local.HasMount
            ? Agent.EventControlFlag.Dismount
            : Agent.EventControlFlag.None;
        dismount &= local.HasMount;
    }

    public override void OnScoreHit(Agent affectedAgent, Agent affectorAgent, WeaponComponentData attackerWeapon,
        bool isBlocked, bool isSiegeEngineHit, in Blow blow, in AttackCollisionData collisionData,
        float damagedHp, float hitDistance, float shotDifficulty)
    {
        if (affectedAgent != defender || affectorAgent != attacker || blow.IsMissile) return;
        contactCount++;
        if (contacts.Count == MaximumContacts) return;
        contacts.Add(new
        {
            time = Mission.CurrentTime,
            utc = DateTime.UtcNow,
            engineFrame = Utilities.EngineFrameNo,
            blocked = isBlocked,
            shield = collisionData.AttackBlockedWithShield,
            collision = collisionData.CollisionResult.ToString(),
            guard = defender.CurrentGuardMode.ToString(),
            presentation = AgentActionData.ObserveDefendingAction(defender, new AgentActionData.ActionChannels(defender)).Mode.ToString(),
            guardInput = defender.MovementFlags.ToString(),
            defenderSpeed = defender.GetRealGlobalVelocity().AsVec2.Length,
            attackDirection = attacker.AttackDirection.ToString(),
            inflictedDamage = blow.InflictedDamage,
            damagedHp
        });
    }

    public object Snapshot() => new
    {
        time = Mission.CurrentTime,
        utc = DateTime.UtcNow,
        engineFrame = Utilities.EngineFrameNo,
        role = local == attacker ? "attacker" : "defender",
        sentInput = input.ToString(),
        enemies = attacker.IsEnemyOf(defender),
        attacker = ReadAgent(attacker),
        defender = ReadAgent(defender),
        contactCount,
        contacts,
        guardChanges
    };

    private static object ReadAgent(Agent agent)
    {
        if (!agent.IsActive()) return new { active = false };
        Vec3 position = agent.Position;
        Vec3 velocity = agent.GetRealGlobalVelocity();
        EquipmentIndex mainHand = agent.GetPrimaryWieldedItemIndex();
        EquipmentIndex offHand = agent.GetOffhandWieldedItemIndex();
        return new
        {
            active = true,
            index = agent.Index,
            mounted = agent.HasMount,
            guard = agent.CurrentGuardMode.ToString(),
            presentation = AgentActionData.ObserveDefendingAction(agent, new AgentActionData.ActionChannels(agent)).Mode.ToString(),
            input = agent.MovementFlags.ToString(),
            health = agent.Health,
            weapon = mainHand != EquipmentIndex.None ? agent.Equipment[mainHand].Item?.StringId : null,
            shield = offHand != EquipmentIndex.None ? agent.Equipment[offHand].Item?.StringId : null,
            position = new { x = position.x, y = position.y, z = position.z },
            velocity = new { x = velocity.x, y = velocity.y, z = velocity.z }
        };
    }

    public override void OnEndMission() => Restore();
    public override void OnRemoveBehavior() => Restore();

    private void Restore()
    {
        if (restored) return;
        restored = true;
        controller.IsDisabled = controllerWasDisabled;
        if (Mission == null || Mission.MissionEnded) return;
        if (!local.IsActive()) return;

        local.MovementFlags = Agent.MovementControlFlag.None;
        local.MovementInputVector = Vec2.Zero;
        local.EventControlFlags = Agent.EventControlFlag.None;
        local.SetWieldedItemIndexAsClient(Agent.HandIndex.MainHand, mainHand, true, false, mainHandUsage);
        local.SetWieldedItemIndexAsClient(Agent.HandIndex.OffHand, offHand, true, false, mainHandUsage);
    }
}
#endif
