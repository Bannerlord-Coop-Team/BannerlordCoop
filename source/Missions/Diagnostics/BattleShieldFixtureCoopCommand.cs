#if DEBUG
using Common.Commands;
using GameInterface;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Diagnostics;

/// <summary>Exercises and observes native shield break on a selected active battle agent.</summary>
public sealed class BattleShieldFixtureCoopCommand : ICoopCommand
{
    public string Prefix => "coop.debug.battle";
    public string Name => "shield_fixture";
    public string Description => "Reads a battle agent's shields or breaks one through the native damage callback.";
    public CoopCommandSide Side => CoopCommandSide.Client;
    public IExpectedArgs[] ExpectedArgs { get; } = new IExpectedArgs[]
    {
        new ExpectedArgs("action", "Use state or break."),
        new ExpectedArgs("agent_id", "The selected battle agent's network ID."),
    };

    public CoopCommandResult ProcessCommand(ICoopCommandArgs args)
    {
        if (!Guid.TryParse(args[1], out Guid targetId))
            return Failed("An active battle agent network ID is required.");

        Mission mission = Mission.Current;
        var battle = mission?.GetMissionBehavior<Battles.CoopBattleController>();
        if (battle == null || !battle.Deployment.IsCommitted ||
            !ContainerProvider.TryResolve<INetworkAgentRegistry>(out var registry) ||
            !registry.TryGetAgentInfo(targetId, out var target) || !IsActiveHere(target.Agent, mission))
            return Failed("The selected agent is not active in a deployed co-op battle.");

        string action = args[0];
        if (action == "state")
            return Report(target, registry, null);
        if (action != "break")
            return Failed("Use state or break.");

        Agent attacker = mission.MainAgent;
        Agent defender = target.Agent;
        if (!IsActiveHere(attacker, mission) || !registry.IsLocallyControlled(attacker) ||
            registry.IsLocallyControlled(targetId) ||
            attacker.Team == null || defender.Team == null || !attacker.Team.IsEnemyOf(defender.Team))
            return Failed("Break requires a local attacker and a remote enemy shield bearer.");

        for (EquipmentIndex slot = EquipmentIndex.WeaponItemBeginSlot;
            slot < EquipmentIndex.NumAllWeaponSlots; slot++)
        {
            MissionWeapon shield = defender.Equipment[slot];
            if (shield.IsEmpty || shield.CurrentUsageItem?.IsShield != true || shield.HitPoints <= 0)
                continue;

            defender.OnShieldDamaged(slot, shield.HitPoints);
            return Report(target, registry, slot);
        }
        return Failed("The selected enemy has no equipped shield with positive hit points.");
    }

    private static bool IsActiveHere(Agent agent, Mission mission) =>
        agent != null && agent.Mission == mission && agent.IsHuman && agent.IsActive();

    private static CoopCommandResult Report(
        CoopAgentInfo target, INetworkAgentRegistry registry, EquipmentIndex? brokenSlot)
    {
        var shields = new List<object>();
        for (EquipmentIndex slot = EquipmentIndex.WeaponItemBeginSlot;
            slot < EquipmentIndex.NumAllWeaponSlots; slot++)
        {
            MissionWeapon shield = target.Agent.Equipment[slot];
            if (!shield.IsEmpty && shield.CurrentUsageItem?.IsShield == true)
                shields.Add(new { slot = (int)slot, hitPoints = shield.HitPoints, item = shield.Item.StringId });
        }

        return new CoopCommandResult(true, "LIVE_TEST_JSON=" + JsonConvert.SerializeObject(new
        {
            agentId = target.AgentId,
            locallyControlled = registry.IsLocallyControlled(target.AgentId),
            brokenSlot = (int?)brokenSlot,
            shields,
        }));
    }

    private static CoopCommandResult Failed(string message) =>
        new CoopCommandResult(false, message, "command_failed");
}
#endif
