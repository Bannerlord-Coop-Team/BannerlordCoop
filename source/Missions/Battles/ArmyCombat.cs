using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Routes live ownership changes to the command of the affected army.</summary>
public interface IArmyCombat : IDisposable
{
    IArmyCommand Command { get; }
    void Enter(BattleArmy[] armies);
    void Activate(NetworkArmyPlan plan);
    ArmyTransfer[] Transfer(BattleArmy army, NetworkArmyTransfer request, out string rejection);
    bool AssignReinforcement(CoopAgentInfo info);
    void OnPuppetRegistered(CoopAgentInfo info);
    void OnFallen(Agent agent);
    void RefreshLiveAuthority();
    IEnumerable<CoopAgentInfo> FieldedAgents(BattleArmy army);
}

/// <summary>Applies host orders without changing the host's plan history.</summary>
public sealed class ArmyCombat : IArmyCombat
{
    private readonly IArmyMembers members;
    private readonly IArmyReserves reserves;
    private readonly Action<Action> enqueue;
    private readonly Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand;
    private readonly Dictionary<string, IArmyCommand> commands = new();
    private readonly HashSet<Guid> transferRequests = new();
    private bool disposed;

    public IArmyCommand Command => members.Army == null ? null : commands[members.Army.LeaderId];

    public ArmyCombat(IArmyMembers members, IArmyReserves reserves, Action<Action> enqueue,
        Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand)
    {
        this.members = members;
        this.reserves = reserves;
        this.enqueue = enqueue;
        this.createCommand = createCommand;
    }

    public void Enter(BattleArmy[] armies)
    {
        foreach (var army in armies)
            commands.Add(army.LeaderId, createCommand(army, members.IsUnavailable));
    }

    public void Dispose() => disposed = true;

    public IEnumerable<CoopAgentInfo> FieldedAgents(BattleArmy army) => commands[army.LeaderId].FieldedAgents();

    public void Activate(NetworkArmyPlan plan)
    {
        if (plan.Fallen != null)
            foreach (var controller in plan.Fallen) members.RecordFallen(controller);
        var command = commands[plan.LeaderId];
        if (!command.IsActive) reserves.Commit(plan.Layout?.Reserves);
        command.Bind(plan);
    }

    public bool AssignReinforcement(CoopAgentInfo info)
    {
        var army = members.FindArmy(info.Agent);
        if (army == null || !commands[army.LeaderId].IsActive) return false;
        var slot = reserves.GetSlot((CoopAgentOrigin)info.Agent.Origin);
        return commands[army.LeaderId].Assign(info, slot, active: true);
    }

    public void OnFallen(Agent agent)
    {
        var army = members.FindArmy(agent);
        if (army == null) return;
        var controller = commands[army.LeaderId].PlayerController(agent);
        if (controller != null && members.RecordFallen(controller)) RefreshLiveAuthority();
    }

    public void RefreshLiveAuthority()
    {
        if (!commands.Values.Any(command => command.IsActive)) return;
        // Let the existing departure handlers finish adoption or withdrawal first.
        enqueue(() =>
        {
            if (disposed) return;
            foreach (var command in commands.Values)
                if (command.IsActive) command.RefreshAuthority();
        });
    }

    public ArmyTransfer[] Transfer(BattleArmy army, NetworkArmyTransfer request, out string rejection)
    {
        rejection = "duplicate request";
        if (!transferRequests.Add(request.RequestId)) return null;
        return commands[army.LeaderId].Transfer(request, out rejection);
    }

    public void OnPuppetRegistered(CoopAgentInfo info)
    {
        foreach (var command in commands.Values) command.ApplyPending(info);
    }
}
