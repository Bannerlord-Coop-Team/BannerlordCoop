#if DEBUG
using Common.Commands;
using Common.Messaging;
using Common.Network;
using GameInterface.Services.Tournaments;
using GameInterface.Services.Tournaments.Data;
using GameInterface.Services.Tournaments.Messages;
using GameInterface.Utils.Commands;
using HarmonyLib;
using Missions.Agents.Packets;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.TournamentGames;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;
using TaleWorlds.ScreenSystem;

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
        new ExpectedArgs("action", "prepare, place, hold, strike, move, speed, release, dismount, camera, state or restore."),
        new ExpectedArgs("first", "Attacker id, world X, direction, horizontal movement or guard speed.", false),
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
        if (args[0] != "state" && args[0] != "restore" && !fixture.CheckCombatants())
            return Failed(fixture.StopReason);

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
            case "speed" when args.Count == 2 && TryNumber(args[1], out float speed) && speed >= 0.98f && speed <= 1.02f:
                applied = fixture.SetHeldGuardSpeed(speed);
                break;
            case "release" when args.Count == 1:
                fixture.Release();
                applied = true;
                break;
            case "dismount" when args.Count == 1:
                fixture.RequestDismount();
                applied = true;
                break;
            case "camera" when args.Count == 1:
                applied = fixture.FrameExchange();
                break;
            case "state" when args.Count == 1:
                return Succeeded(fixture.Snapshot());
            case "restore" when args.Count == 1:
                mission.RemoveMissionBehavior(fixture);
                if (fixture.EquipmentRestoreError != null)
                    return Failed(fixture.EquipmentRestoreError);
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
        if (!TryGetCombatant(attackerId, mission, out CoopAgentInfo attackerInfo)
            || !TryGetCombatant(defenderId, mission, out CoopAgentInfo defenderInfo)
            || attackerInfo.CurrentAuthority == defenderInfo.CurrentAuthority
            || (Agent.Main != attackerInfo.Agent && Agent.Main != defenderInfo.Agent)
            || !agents.IsLocallyControlled(Agent.Main))
        {
            return Failed("Two registered combatants controlled by separate clients are required.");
        }

        Agent attacker = attackerInfo.Agent;
        Agent defender = defenderInfo.Agent;
        var controller = mission.GetMissionBehavior<MissionMainAgentController>();
        if (controller == null || !attacker.CombatActionsEnabled || !defender.CombatActionsEnabled)
            return Failed("Both combatants must be able to fight in the active mission.");
        if (attacker.Team == null || defender.Team == null || !attacker.IsEnemyOf(defender))
            return Failed("The combatants must be on opposing teams.");

        var fixture = new GuardExchangeFixture(agents, attackerInfo, defenderInfo, Agent.Main, controller);
        bool prepared = false;
        string prepareError;
        try
        {
            mission.AddMissionBehavior(fixture);
            if (fixture.TryPrepare(equipment == "shield", out prepareError))
            {
                CoopCommandResult result = Succeeded(fixture.Snapshot());
                prepared = true;
                return result;
            }
        }
        finally
        {
            if (!prepared && fixture.Mission == mission)
                mission.RemoveMissionBehavior(fixture);
        }

        return Failed(fixture.EquipmentRestoreError == null
            ? prepareError : $"{prepareError} {fixture.EquipmentRestoreError}");
    }

    private bool TryGetCombatant(string id, Mission mission, out CoopAgentInfo info)
    {
        info = null;
        if (!Guid.TryParse(id, out Guid networkId) || !agents.TryGetAgentInfo(networkId, out info))
            return false;
        Agent agent = info.Agent;
        return agent != null && agent.Mission == mission && agent.IsHuman && agent.IsActive();
    }

    private static bool TryNumber(string value, out float result) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
        && !float.IsNaN(result) && !float.IsInfinity(result);

    private static CoopCommandResult Succeeded(object state) =>
        new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(state));

    private static CoopCommandResult Failed(string message) => new CoopCommandResult(false, message, "command_failed");
}

/// <summary>Stages a mounted shield in a saved field loadout before the combatants spawn.</summary>
public sealed class FieldGuardLoadoutCoopCommand : ICoopCommand
{
    private const EquipmentIndex ShieldSlot = EquipmentIndex.Weapon3;
    private readonly ICommandObjectResolver resolver;
    private (Hero Hero, Equipment Equipment, EquipmentElement Original, EquipmentElement Staged)? loadout;

    public FieldGuardLoadoutCoopCommand(ICommandObjectResolver resolver) => this.resolver = resolver;

    public string Prefix => "coop.debug.battle";
    public string Name => "guard_field_loadout";
    public string Description => "Prepares or restores the field guard fixture's shield slot.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "prepare or restore."),
        new ExpectedArgs("hero", "Defending hero id in prepare.", false),
        new ExpectedArgs("shield", "Shield item id in prepare.", false)
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (args[0] == "restore" && args.Count == 1)
            return Restore();
        if (args[0] != "prepare" || args.Count != 3)
            return Failed("Use prepare with a hero and shield or restore the staged loadout.");
        if (loadout.HasValue)
            return Failed("Restore the field guard loadout first.");
        if (!resolver.TryResolveHero(args[1], out Hero hero, out string error)
            || !resolver.TryResolveItemObject(args[2], out ItemObject shield, out error))
            return Failed(error);
        if (hero.PartyBelongedTo == null || hero.PartyBelongedTo.MapEvent != null)
            return Failed("The defending hero's party must be outside a battle.");
        if (shield.ItemType != ItemObject.ItemTypeEnum.Shield || !Equipment.IsItemFitsToSlot(ShieldSlot, shield))
            return Failed("A shield that fits the fourth weapon slot is required.");

        Equipment equipment = hero.BattleEquipment;
        EquipmentElement original = equipment[ShieldSlot];
        if (!original.IsEmpty && original.Item.ItemType != ItemObject.ItemTypeEnum.Arrows)
            return Failed("The defender's fourth weapon slot must be empty or carry arrows.");

        var staged = new EquipmentElement(shield);
        loadout = (hero, equipment, original, staged);
        equipment[ShieldSlot] = staged;
        return equipment[ShieldSlot].Equals(staged)
            ? new CoopCommandResult(true, $"Field guard shield equipped: {shield.StringId}.")
            : Failed("The field guard shield could not be equipped.");
    }

    private CoopCommandResult Restore()
    {
        if (!loadout.HasValue)
            return new CoopCommandResult(true, "The field guard loadout is already restored.");

        var (hero, equipment, original, staged) = loadout.Value;
        if (hero.PartyBelongedTo?.MapEvent != null)
            return Failed("Leave the field battle before restoring the shield slot.");
        EquipmentElement current = equipment[ShieldSlot];
        if (!ReferenceEquals(hero.BattleEquipment, equipment) || (!current.Equals(original) && !current.Equals(staged)))
            return Failed("The defender's battle loadout changed while the shield was staged.");

        if (!current.Equals(original))
            equipment[ShieldSlot] = original;
        if (!equipment[ShieldSlot].Equals(original))
            return Failed("The defender's original shield slot could not be restored.");

        loadout = null;
        return new CoopCommandResult(true, "Field guard loadout restored.");
    }

    private static CoopCommandResult Failed(string message) => new CoopCommandResult(false, message, "command_failed");
}

/// <summary>Starts one native arena round with the two enrolled guard-fixture players on opposing teams.</summary>
public sealed class StartArenaGuardDuelCoopCommand : ICoopCommand
{
    private readonly ITournamentSessionRegistry sessions;
    private readonly ITournamentGameInterface tournament;
    private readonly INetwork network;
    private readonly IMessageBroker messages;

    public StartArenaGuardDuelCoopCommand(ITournamentSessionRegistry sessions, ITournamentGameInterface tournament,
        INetwork network, IMessageBroker messages)
    {
        this.sessions = sessions;
        this.tournament = tournament;
        this.network = network;
        this.messages = messages;
    }

    public string Prefix => "coop.debug.battle";
    public string Name => "start_guard_arena_duel";
    public string Description => "Starts a two-player guard fixture in a prepared Empire arena tournament.";
    public CoopCommandSide Side => CoopCommandSide.Server;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("session", "Prepared tournament session id."),
        new ExpectedArgs("attacker", "Attacking player controller id."),
        new ExpectedArgs("defender", "Defending player controller id."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!sessions.TryGet(args[0], out var session) || session.Phase != TournamentSessionPhase.Preparation
            || !tournament.TryRehydrateGame(session, out var native) || native.Town.Settlement.Culture.StringId != "empire")
        {
            return new CoopCommandResult(false, "A prepared Empire tournament is required.", "command_failed");
        }
        var players = session.Contestants.Where(contestant => contestant.IsHuman && !contestant.IsReplaced).ToArray();
        var attacker = Array.Find(players, player => player.ControllerId == args[1]);
        var defender = Array.Find(players, player => player.ControllerId == args[2]);
        if (players.Length != 2 || attacker == null || defender == null || attacker == defender)
        {
            return new CoopCommandResult(false, "Both enrolled arena players are required.", "command_failed");
        }
        if (!tournament.TryApplyLockedPrize(session))
        {
            return new CoopCommandResult(false, "The arena tournament prize is unavailable.", "command_failed");
        }
        messages.Publish(this, new TournamentNativeStateChanged());

        const string roundId = "r3";
        const string matchId = "r3m0";
        var teams = new[]
        {
            new TournamentTeamData("t0", new[] { attacker.SlotId }, 0, false, 0xFFD64D46, null),
            new TournamentTeamData("t1", new[] { defender.SlotId }, 0, false, 0xFF4082C4, null),
        };
        // One fighter per team selects the native Empire sparring-sword and shield loadout.
        var match = new TournamentMatchData(matchId, roundId, (int)TournamentMatch.MatchState.Ready,
            1, 1, teams, Array.Empty<string>(), (int)TournamentGame.QualificationMode.TeamScore);
        // The native bracket view reads four rounds. Only the final is played by this fixture.
        var rounds = new[]
        {
            new TournamentRoundData("r0", 0, 0, Array.Empty<TournamentMatchData>()),
            new TournamentRoundData("r1", 1, 0, Array.Empty<TournamentMatchData>()),
            new TournamentRoundData("r2", 2, 0, Array.Empty<TournamentMatchData>()),
            new TournamentRoundData(roundId, 3, 0, new[] { match }),
        };
        var status = sessions.TryStart(session.SessionId, session.Revision, attacker.ControllerId,
            rounds, matchId, out var started);
        if (status != TournamentMutationStatus.Applied)
            return new CoopCommandResult(false, $"The arena duel could not start ({status}).", "command_failed");

        network.SendAll(new NetworkTournamentSessionSnapshot(started));
        messages.Publish(this, new TournamentSessionUpdated(started));
        network.SendAll(new NetworkEnterTournamentMission(started, false));
        return new CoopCommandResult(true, $"Guard arena duel started. MatchId: {matchId}");
    }
}

/// <summary>Feeds development-only input to a live combatant and records genuine melee contacts.</summary>
internal sealed class GuardExchangeFixture : MissionLogic
{
    private const int MaximumContacts = 32;
    private const int MaximumGuardChanges = 32;
    private const float MountedAimHeightOffset = 0.7f;
    private static readonly MethodInfo PlayerControlTick = AccessTools.Method(
        typeof(MissionMainAgentController), nameof(MissionMainAgentController.OnPreMissionTick));
    private static readonly MethodInfo IsGameKeyDown = AccessTools.Method(
        typeof(InputContext), nameof(InputContext.IsGameKeyDown), new[] { typeof(int) });
    private readonly Harmony inputPatch = new Harmony("coop.debug.battle.guard-fixture");
    private readonly INetworkAgentRegistry agents;
    private readonly (CoopAgentInfo Info, long Revision) attackerAuthority;
    private readonly (CoopAgentInfo Info, long Revision) defenderAuthority;
    private readonly Agent attacker;
    private readonly Agent defender;
    private readonly Agent local;
    private readonly MissionMainAgentController controller;
    private AgentEquipmentData originalHands;
    private readonly List<object> contacts = new List<object>();
    private readonly List<object> guardChanges = new List<object>();
    private MissionScreen cameraScreen;
    private Camera camera;
    private object removal;
    private (int Channel, ActionIndexCache Action, float Speed)? originalGuardSpeed;
    private Agent.MovementControlFlag input;
    private float releaseAt;
    private bool dismount;
    private bool hasInputControl;
    private bool inputPatchInstalled;
    private bool guardChangesTruncated;
    private int contactCount;
    private int inputTicks;
    private int combatKeyReads;
    private Agent.GuardMode lastGuard = Agent.GuardMode.None;
    private Agent.GuardMode lastPresentation = Agent.GuardMode.None;

    public GuardExchangeFixture(INetworkAgentRegistry agents, CoopAgentInfo attackerInfo, CoopAgentInfo defenderInfo,
        Agent local, MissionMainAgentController controller)
    {
        this.agents = agents;
        attackerAuthority = (attackerInfo, attackerInfo.AuthorityRevision);
        defenderAuthority = (defenderInfo, defenderInfo.AuthorityRevision);
        attacker = attackerInfo.Agent;
        defender = defenderInfo.Agent;
        this.local = local;
        this.controller = controller;
    }

    public Vec2 Movement { get; set; }
    public string StopReason { get; private set; }
    public string EquipmentRestoreError { get; private set; }

    public bool TryPrepare(bool useShield, out string error)
    {
        if (local.Controller != AgentControllerType.Player || controller.IsDisabled || !controller._activated)
        {
            error = "The native player controller must be active before preparing the exchange.";
            return false;
        }

        if (!AgentEquipmentData.HasSafeWeaponSlots(local.Equipment)
            || !AgentEquipmentData.TryCapture(local, out var originalEquipment))
        {
            error = "The local agent's equipment is unavailable.";
            return false;
        }

        EquipmentIndex melee = FindWeapon(local, shield: false);
        bool needsShield = local == defender && useShield;
        EquipmentIndex shield = needsShield ? FindWeapon(local, shield: true) : EquipmentIndex.None;
        if (melee == EquipmentIndex.None || (needsShield && shield == EquipmentIndex.None))
        {
            error = "The local agent needs the requested gear in its existing loadout.";
            return false;
        }

        originalHands = new AgentEquipmentData((EquipmentIndex)originalEquipment.MainHandIndex,
            (EquipmentIndex)originalEquipment.OffHandIndex, originalEquipment.MainHandUsageIndex,
            originalEquipment.MainHandItemId, originalEquipment.OffHandItemId);
        int usage = local.Equipment[melee].CurrentUsageIndex;
        // A partial wield change must still let fixture removal restore the original loadout.
        hasInputControl = true;
        if (!new AgentEquipmentData(melee, shield, usage).TryApplyForAction(local))
        {
            error = "The local agent did not equip the requested guard loadout.";
            return false;
        }
        // Feed the native controller the button state, then set the requested direction for this frame.
        inputPatchInstalled = true;
        inputPatch.Patch(IsGameKeyDown, prefix: new HarmonyMethod(
            AccessTools.Method(typeof(GuardExchangeFixture), nameof(ReadCombatKey))));
        inputPatch.Patch(PlayerControlTick, postfix: new HarmonyMethod(
            AccessTools.Method(typeof(GuardExchangeFixture), nameof(ApplyAfterPlayerControlTick))));
        error = null;
        return true;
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

    public void Release()
    {
        RestoreGuardSpeed();
        input = Agent.MovementControlFlag.None;
    }
    public void RequestDismount() => dismount = true;

    public bool SetHeldGuardSpeed(float speed)
    {
        if (local != defender || (input & Agent.MovementControlFlag.DefendBlock) == 0) return false;
        for (int channel = 1; channel >= 0; channel--)
        {
            if (local.GetCurrentActionStage(channel) != Agent.ActionStage.Defend
                || ToGuardMode(local.GetCurrentActionDirection(channel)) == Agent.GuardMode.None)
                continue;

            ActionIndexCache action = local.GetCurrentAction(channel);
            if (action == ActionIndexCache.act_none) continue;
            if (originalGuardSpeed is { } saved && (saved.Channel != channel || saved.Action != action))
                RestoreGuardSpeed();
            originalGuardSpeed ??= (channel, action, AgentActionData.GetCurrentActionSpeed(local, channel));
            local.SetCurrentActionSpeed(channel, speed);
            return true;
        }
        return false;
    }

    private void RestoreGuardSpeed()
    {
        if (originalGuardSpeed is { } saved && local.GetCurrentAction(saved.Channel) == saved.Action)
            local.SetCurrentActionSpeed(saved.Channel, saved.Speed);
        originalGuardSpeed = null;
    }

    public bool FrameExchange()
    {
        if (ScreenManager.TopScreen is not MissionScreen screen || screen.Mission != Mission
            || screen.CombatCamera == null
            || (screen.CustomCamera != null && !ReferenceEquals(screen.CustomCamera, camera)))
            return false;

        Vec3 axis = defender.Position - attacker.Position;
        axis.z = 0f;
        if (axis.LengthSquared < 0.01f) return false;
        axis = axis.NormalizedCopy();
        var side = new Vec3(-axis.y, axis.x, 0f);
        Vec3 center = (attacker.Position + defender.Position) * 0.5f + (Vec3.Up * 1.45f);
        Vec3 eye = center - (axis * 2.25f) + (side * 2.5f) + (Vec3.Up * 0.85f);
        if (camera == null)
        {
            cameraScreen = screen;
            camera = Camera.CreateCamera();
        }
        camera.FillParametersFrom(screen.CombatCamera);
        camera.LookAt(eye, center, Vec3.Up);
        screen.CustomCamera = camera;
        return true;
    }

    public override void OnPreDisplayMissionTick(float dt)
    {
        if (!hasInputControl || !defender.IsActive()) return;
        Agent.GuardMode guard = defender.CurrentGuardMode;
        var directions = ReadGuardDirections(defender);
        Agent.GuardMode presentation = directions.Presentation;
        if (guard == lastGuard && presentation == lastPresentation) return;

        lastGuard = guard;
        lastPresentation = presentation;
        if (guardChanges.Count == MaximumGuardChanges)
        {
            guardChangesTruncated = true;
            return;
        }
        guardChanges.Add(new
        {
            utc = DateTime.UtcNow,
            guard = guard.ToString(),
            presentation = presentation.ToString(),
            channel0 = ReadChannel(defender, 0, directions.Channel0),
            channel1 = ReadChannel(defender, 1, directions.Channel1)
        });
    }

    public bool CheckCombatants()
    {
        if (!hasInputControl) return false;
        if (Mission.MainAgent != local || !attacker.IsActive() || !defender.IsActive())
        {
            Stop("The selected combatants are no longer active.");
            return false;
        }
        if (!HasSameAuthority(attackerAuthority) || !HasSameAuthority(defenderAuthority))
        {
            Stop("A combatant changed network owners during the exchange.");
            return false;
        }
        return true;
    }

    private static void ApplyAfterPlayerControlTick(MissionMainAgentController __instance)
    {
        var fixture = __instance.Mission?.GetMissionBehavior<GuardExchangeFixture>();
        if (fixture != null && ReferenceEquals(fixture.controller, __instance))
            fixture.ApplyInput();
    }

    private static bool ReadCombatKey(InputContext __instance, int gameKey, ref bool __result)
    {
        if (gameKey != CombatHotKeyCategory.Attack && gameKey != CombatHotKeyCategory.Defend)
            return true;

        var fixture = TaleWorlds.MountAndBlade.Mission.Current?.GetMissionBehavior<GuardExchangeFixture>();
        if (fixture == null || !ReferenceEquals(fixture.controller.MissionScreen?.SceneLayer?.Input, __instance)
            || !fixture.CheckCombatants())
            return true;

        fixture.combatKeyReads++;
        __result = gameKey == CombatHotKeyCategory.Attack
            ? (fixture.input & Agent.MovementControlFlag.AttackMask) != 0 && fixture.Mission.CurrentTime < fixture.releaseAt
            : (fixture.input & Agent.MovementControlFlag.DefendBlock) != 0;
        return false;
    }

    private void ApplyInput()
    {
        if (!CheckCombatants()) return;
        inputTicks++;
        if ((input & Agent.MovementControlFlag.AttackMask) != 0 && Mission.CurrentTime >= releaseAt)
            Release();

        Agent other = local == attacker ? defender : attacker;
        Vec3 aim = other.Position - local.Position;
        aim.z = 0f;
        if (other.HasMount != local.HasMount)
            aim.z = other.HasMount ? MountedAimHeightOffset : -MountedAimHeightOffset;
        if (aim.LengthSquared > 0.001f)
            local.LookDirection = aim.NormalizedCopy();

        local.MovementInputVector = Movement;
        local.MovementFlags = input;
        local.EventControlFlags = dismount && local.HasMount
            ? Agent.EventControlFlag.Dismount
            : Agent.EventControlFlag.None;
        dismount &= local.HasMount;
    }

    private bool HasSameAuthority((CoopAgentInfo Info, long Revision) expected) =>
        agents.TryGetAgentInfo(expected.Info.AgentId, out CoopAgentInfo current)
        && current == expected.Info && current.AuthorityRevision == expected.Revision;

    public override void OnScoreHit(Agent affectedAgent, Agent affectorAgent, WeaponComponentData attackerWeapon,
        bool isBlocked, bool isSiegeEngineHit, in Blow blow, in AttackCollisionData collisionData,
        float damagedHp, float hitDistance, float shotDifficulty)
    {
        if (!hasInputControl || affectedAgent != defender || affectorAgent != attacker || blow.IsMissile) return;
        contactCount++;
        if (contacts.Count == MaximumContacts) return;
        var directions = ReadGuardDirections(defender);
        contacts.Add(new
        {
            time = Mission.CurrentTime,
            utc = DateTime.UtcNow,
            engineFrame = Utilities.EngineFrameNo,
            blocked = isBlocked,
            shield = collisionData.AttackBlockedWithShield,
            collision = collisionData.CollisionResult.ToString(),
            guard = defender.CurrentGuardMode.ToString(),
            presentation = directions.Presentation.ToString(),
            guardInput = defender.MovementFlags.ToString(),
            defenderSpeed = defender.GetRealGlobalVelocity().AsVec2.Length,
            attackDirection = attacker.AttackDirection.ToString(),
            inflictedDamage = blow.InflictedDamage,
            damagedHp,
            defenderChannel0 = ReadChannel(defender, 0, directions.Channel0),
            defenderChannel1 = ReadChannel(defender, 1, directions.Channel1)
        });
    }

    public object Snapshot() => new
    {
        time = Mission.CurrentTime,
        utc = DateTime.UtcNow,
        engineFrame = Utilities.EngineFrameNo,
        role = local == attacker ? "attacker" : "defender",
        stopReason = StopReason,
        equipmentRestoreError = EquipmentRestoreError,
        sentInput = input.ToString(),
        inputTicks,
        combatKeyReads,
        enemies = attacker.IsActive() && defender.IsActive() && attacker.IsEnemyOf(defender),
        attacker = ReadAgent(attacker),
        defender = ReadAgent(defender),
        removal,
        contactCount,
        contacts,
        guardChanges,
        guardChangesTruncated
    };

    private static object ReadAgent(Agent agent)
    {
        if (!agent.IsActive()) return new { active = false };
        Vec3 position = agent.Position;
        Vec3 velocity = agent.GetRealGlobalVelocity();
        bool equipmentReady = AgentEquipmentData.HasSafeWeaponSlots(agent.Equipment);
        EquipmentIndex mainHand = equipmentReady ? agent.GetPrimaryWieldedItemIndex() : EquipmentIndex.None;
        EquipmentIndex offHand = equipmentReady ? agent.GetOffhandWieldedItemIndex() : EquipmentIndex.None;
        var directions = ReadGuardDirections(agent);
        return new
        {
            active = true,
            index = agent.Index,
            mounted = agent.HasMount,
            guard = agent.CurrentGuardMode.ToString(),
            presentation = directions.Presentation.ToString(),
            input = agent.MovementFlags.ToString(),
            health = agent.Health,
            weapon = mainHand != EquipmentIndex.None ? agent.Equipment[mainHand].Item?.StringId : null,
            shield = offHand != EquipmentIndex.None ? agent.Equipment[offHand].Item?.StringId : null,
            position = new { x = position.x, y = position.y, z = position.z },
            velocity = new { x = velocity.x, y = velocity.y, z = velocity.z },
            channel0 = ReadChannel(agent, 0, directions.Channel0),
            channel1 = ReadChannel(agent, 1, directions.Channel1)
        };
    }

    private static object ReadChannel(Agent agent, int channel, Agent.UsageDirection direction) => new
    {
        type = agent.GetCurrentActionType(channel).ToString(),
        stage = agent.GetCurrentActionStage(channel).ToString(),
        direction = direction.ToString()
    };

    private static (Agent.UsageDirection Channel0, Agent.UsageDirection Channel1, Agent.GuardMode Presentation)
        ReadGuardDirections(Agent agent)
    {
        Agent.UsageDirection channel0 = agent.GetCurrentActionDirection(0);
        Agent.UsageDirection channel1 = agent.GetCurrentActionDirection(1);
        Agent.GuardMode guard = ToGuardMode(channel1);
        return (channel0, channel1, guard != Agent.GuardMode.None ? guard : ToGuardMode(channel0));
    }

    private static Agent.GuardMode ToGuardMode(Agent.UsageDirection direction) => direction switch
    {
        Agent.UsageDirection.DefendLeft => Agent.GuardMode.Left,
        Agent.UsageDirection.DefendRight => Agent.GuardMode.Right,
        Agent.UsageDirection.DefendUp => Agent.GuardMode.Up,
        Agent.UsageDirection.DefendDown => Agent.GuardMode.Down,
        _ => Agent.GuardMode.None
    };

    public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
    {
        if (!hasInputControl || (affectedAgent != attacker && affectedAgent != defender)) return;

        string striker = "other";
        if (affectorAgent == attacker) striker = "attacker";
        else if (affectorAgent == defender) striker = "defender";
        removal = new
        {
            utc = DateTime.UtcNow,
            victim = affectedAgent == defender ? "defender" : "attacker",
            striker,
            state = agentState.ToString()
        };
        Stop("A combatant left the exchange.");
    }

    public override void OnEndMission() => Stop("The guard fixture's mission ended.");
    public override void OnRemoveBehavior() => Stop("The guard fixture was restored.");

    private void Stop(string reason)
    {
        if (!hasInputControl) return;
        hasInputControl = false;
        StopReason = reason;
        if (inputPatchInstalled)
        {
            inputPatch.Unpatch(PlayerControlTick, HarmonyPatchType.Postfix, inputPatch.Id);
            inputPatch.Unpatch(IsGameKeyDown, HarmonyPatchType.Prefix, inputPatch.Id);
            inputPatchInstalled = false;
        }
        if (camera != null)
        {
            if (ReferenceEquals(cameraScreen.CustomCamera, camera))
                cameraScreen.CustomCamera = null;
            camera.ReleaseCamera();
            camera = null;
        }
        if (Mission == null || Mission.MissionEnded) return;
        if (!local.IsActive() || !agents.IsLocallyControlled(local)) return;

        Release();
        local.MovementFlags = Agent.MovementControlFlag.None;
        local.MovementInputVector = Vec2.Zero;
        local.EventControlFlags = Agent.EventControlFlag.None;
        if (!originalHands.TryApplyForAction(local))
            EquipmentRestoreError = "The original wielded items could not be restored from the current loadout.";
    }
}
#endif
