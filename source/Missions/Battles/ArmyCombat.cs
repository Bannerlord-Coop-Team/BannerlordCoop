using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.TroopSupply;
using GameInterface.Services.Players;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Routes live ownership changes to the command of the affected army.</summary>
public interface IArmyCombat : IDisposable
{
    IArmyCommand Command { get; }
    IEnumerable<string> Fallen { get; }
    void Enter();
    void Activate(NetworkArmyPlan plan);
    void RequestTransfer(int[] sources, int destination, int count);
    ArmyTransfer[] Transfer(BattleArmy army, NetworkArmyTransfer request);
    bool AssignReinforcement(CoopAgentInfo info);
    void OnPuppetRegistered(CoopAgentInfo info);
    void OnFallen(Agent agent);
    void RefreshLiveAuthority();
    IEnumerable<CoopAgentInfo> FieldedAgents(BattleArmy army);
}

/// <summary>Applies host orders without changing the host's plan history.</summary>
public sealed class ArmyCombat : IArmyCombat
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly IPlayerManager players;
    private readonly ArmyRoster roster;
    private readonly IArmyReserves reserves;
    private readonly Action<Action> enqueue;
    private readonly Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand;
    private readonly Dictionary<string, IArmyCommand> commands = new();
    private readonly HashSet<string> fallen = new();
    private readonly HashSet<Guid> transferRequests = new();
    private bool disposed;

    public IArmyCommand Command => roster.Army == null ? null : commands[roster.Army.LeaderId];
    public IEnumerable<string> Fallen => fallen;

    public ArmyCombat(IBattleNetwork network, IMessageBroker broker, IBattleSession session, IPlayerManager players,
        ArmyRoster roster, IArmyReserves reserves, Action<Action> enqueue,
        Func<BattleArmy, Func<string, bool>, IArmyCommand> createCommand)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.players = players;
        this.roster = roster;
        this.reserves = reserves;
        this.enqueue = enqueue;
        this.createCommand = createCommand;
    }

    public void Enter()
    {
        foreach (var army in roster.Armies)
            commands.Add(army.LeaderId, createCommand(army, IsUnavailable));
    }

    public void Dispose() => disposed = true;

    private bool IsUnavailable(string id) => roster.IsDeparted(id) || fallen.Contains(id);

    public IEnumerable<CoopAgentInfo> FieldedAgents(BattleArmy army) => commands[army.LeaderId].FieldedAgents();

    public void Activate(NetworkArmyPlan plan)
    {
        if (plan.Fallen != null) fallen.UnionWith(plan.Fallen);
        var command = commands[plan.LeaderId];
        if (!command.IsActive) reserves.Commit(plan.Layout?.Reserves);
        command.Bind(plan);
    }

    public bool AssignReinforcement(CoopAgentInfo info)
    {
        var army = roster.FindArmy(info.Agent);
        if (army == null || !commands[army.LeaderId].IsActive) return false;
        var slot = reserves.GetSlot((CoopAgentOrigin)info.Agent.Origin);
        return commands[army.LeaderId].Assign(info, slot, active: true);
    }

    public void OnFallen(Agent agent)
    {
        if (roster.Armies.Length == 0 || agent?.Character is not CharacterObject character || !character.IsHero
            || !players.TryGetPlayer(character.HeroObject, out var player) || !fallen.Add(player.ControllerId)) return;
        RefreshLiveAuthority();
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

    public void RequestTransfer(int[] sources, int destination, int count)
    {
        if (disposed || Command?.IsActive != true || string.IsNullOrEmpty(session.HostControllerId)) return;
        var request = new NetworkArmyTransfer(session.InstanceId, session.HostEpoch, session.OwnControllerId,
            sources, destination, count);
        if (session.IsLocalHost) broker.Publish(this, request);
        else network.Send(session.HostControllerId, request);
    }

    public ArmyTransfer[] Transfer(BattleArmy army, NetworkArmyTransfer request)
    {
        if (!transferRequests.Add(request.RequestId)) return null;
        return commands[army.LeaderId].Transfer(request);
    }

    public void OnPuppetRegistered(CoopAgentInfo info)
    {
        foreach (var command in commands.Values) command.ApplyPending(info);
    }
}
