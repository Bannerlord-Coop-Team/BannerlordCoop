using Common;
using Common.Logging;
using Common.Messaging;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using GameInterface.Services.MapEvents.TroopSupply;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.ViewModelCollection.OrderOfBattle;

namespace Missions.Battles;

public interface IArmyDeployment : IDisposable
{
    BattleArmy Army { get; }
    bool IsLeader { get; }
    bool IsRosterReady { get; }
    bool Contains(Agent agent);
    void Bind(OrderOfBattleVM view);
    void RegisterPuppet(Guid id);
    void OpenLayout();
    void Flush(float dt);
    void CatchUp(string controllerId);
}

/// <summary>Shares the fielded roster within one army. Only its leader distributes troops between slots.</summary>
public class ArmyDeployment : IArmyDeployment
{
    private readonly IBattleNetwork network;
    private readonly IMessageBroker broker;
    private readonly IBattleSession session;
    private readonly INetworkAgentRegistry registry;
    private readonly IAgentFormationAssigner assigner;
    private readonly HashSet<string> waitingFor = new();
    private readonly Dictionary<Guid, string> pendingAgents = new();
    private readonly HashSet<string> departed = new();
    private float pendingSeconds;
    private OrderOfBattleVM view;
    private NetworkArmyDeployment layout;
    private bool open;
    private bool dirty;
    private bool disposed;

    public BattleArmy Army { get; private set; }
    public bool IsLeader => Army != null && session.IsOwn(Army.LeaderId);
    public bool IsRosterReady => waitingFor.Count == 0 && pendingAgents.Count == 0;

    public ArmyDeployment(IBattleNetwork network, IMessageBroker broker, IBattleSession session,
        INetworkAgentRegistry registry, IAgentFormationAssigner assigner)
    {
        this.network = network;
        this.broker = broker;
        this.session = session;
        this.registry = registry;
        this.assigner = assigner;
        broker.Subscribe<PlayerEnteredBattle>(Handle_Entered);
        broker.Subscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Subscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Subscribe<MissionPeerLeft>(Handle_Left);
        broker.Subscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Subscribe<NetworkArmyDeployment>(Handle_Layout);
    }

    public void Dispose()
    {
        disposed = true;
        broker.Unsubscribe<PlayerEnteredBattle>(Handle_Entered);
        broker.Unsubscribe<BattleAgentFormationChanged>(Handle_FormationChanged);
        broker.Unsubscribe<NetworkArmyRoster>(Handle_Roster);
        broker.Unsubscribe<MissionPeerLeft>(Handle_Left);
        broker.Unsubscribe<MissionPeerDisconnected>(Handle_Disconnected);
        broker.Unsubscribe<NetworkArmyDeployment>(Handle_Layout);
    }

    private void Handle_Entered(MessagePayload<PlayerEnteredBattle> payload)
    {
        if (Army != null) return;
        Army = payload.What.Armies?.FirstOrDefault(a => a.Controllers.Contains(session.OwnControllerId));
        if (Army == null) return;

        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id)) waitingFor.Add(id);
    }

    public bool Contains(Agent agent) => Army != null && agent.Origin is CoopAgentOrigin origin
        && Army.MapEventPartyIds.Contains(origin.MapEventPartyId);

    // Reliable delivery orders the batches, but team setup and the render budget can still defer registration.
    private void Handle_Roster(MessagePayload<NetworkArmyRoster> payload)
    {
        GameThread.RunSafe(() =>
        {
            var roster = payload.What;
            if (disposed || roster.InstanceId != session.InstanceId || !waitingFor.Remove(roster.ControllerId)) return;
            foreach (var id in roster.Agents ?? Array.Empty<Guid>())
                if (!registry.TryGetAgentInfo(id, out _)) pendingAgents[id] = roster.ControllerId;
        }, context: nameof(Handle_Roster));
    }

    private void Handle_Left(MessagePayload<MissionPeerLeft> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Handle_Disconnected(MessagePayload<MissionPeerDisconnected> payload) =>
        Depart(payload.What.InstanceId, payload.What.ControllerId);

    private void Depart(string instanceId, string controllerId)
    {
        GameThread.RunSafe(() =>
        {
            if (disposed || instanceId != session.InstanceId || Army?.Controllers.Contains(controllerId) != true) return;
            departed.Add(controllerId);
            waitingFor.Remove(controllerId);
            foreach (var id in pendingAgents.Where(p => p.Value == controllerId).Select(p => p.Key).ToArray())
                pendingAgents.Remove(id);
        }, context: nameof(Depart));
    }

    public void Bind(OrderOfBattleVM view)
    {
        this.view = view;
        if (IsLeader) return;
        view.IsPlayerGeneral = false;
        foreach (var item in view._allFormations) item.IsControlledByPlayer = false;
    }

    public void RegisterPuppet(Guid id) => pendingAgents.Remove(id);

    public void OpenLayout()
    {
        open = true;
        if (IsLeader) dirty = true;
        else if (layout != null) ApplyLayout();
    }

    private void Handle_FormationChanged(MessagePayload<BattleAgentFormationChanged> payload)
    {
        if (open && IsLeader && Contains(payload.What.Agent)) dirty = true;
    }

    public void Flush(float dt)
    {
        // Once every owner has sent its final batch, a missing puppet is a local spawn failure, not a slow peer.
        if (waitingFor.Count == 0 && pendingAgents.Count > 0 && (pendingSeconds += dt) >= 15f)
        {
            LogManager.GetLogger<ArmyDeployment>().Error("Could not field army agents {Agents}", pendingAgents.Keys);
            pendingAgents.Clear();
            Mission.Current.EndMission();
            return;
        }
        if (!dirty || disposed) return;
        var slots = new Dictionary<int, List<Guid>>();
        foreach (var controller in Army.Controllers)
        {
            foreach (var info in registry.GetAgents(controller))
            {
                var agent = info.Agent;
                if (agent == null || agent.IsMount || !agent.IsActive() || !Contains(agent)) continue;
                int slot = (int?)agent.Formation?.FormationIndex ?? -1;
                if (view != null && slot >= view._allFormations.Count) continue;
                if (!slots.TryGetValue(slot, out var ids))
                {
                    ids = new List<Guid>();
                    slots.Add(slot, ids);
                }
                ids.Add(info.AgentId);
            }
        }

        if (view != null)
        {
            foreach (var item in view._allFormations)
                if (!slots.ContainsKey(item.Formation.Index)) slots.Add(item.Formation.Index, new List<Guid>());
        }

        layout = new NetworkArmyDeployment(session.InstanceId, Army.LeaderId, (layout?.Revision ?? 0) + 1,
            slots.Select(pair => new ArmyFormation(pair.Key, pair.Value.ToArray(),
                pair.Key < 0 || view == null ? DeploymentFormationClass.Unset : view._allFormations[pair.Key].GetOrderOfBattleClass())).ToArray());
        dirty = false;
        foreach (var id in Army.Controllers)
            if (!session.IsOwn(id) && !departed.Contains(id)) network.Send(id, layout);
    }

    public void CatchUp(string controllerId)
    {
        if (IsLeader && layout != null && Army.Controllers.Contains(controllerId))
            network.Send(controllerId, layout);
    }

    private void Handle_Layout(MessagePayload<NetworkArmyDeployment> payload)
    {
        GameThread.RunSafe(() =>
        {
            var next = payload.What;
            if (disposed || Army == null || IsLeader || departed.Contains(next.LeaderId) || next.InstanceId != session.InstanceId
                || next.LeaderId != Army.LeaderId || next.Revision <= (layout?.Revision ?? 0)) return;
            layout = next;
            if (open) ApplyLayout();
        }, context: nameof(Handle_Layout));
    }

    private void ApplyLayout()
    {
        var formations = layout.Formations ?? Array.Empty<ArmyFormation>();
        if (view != null)
        {
            // The native class callbacks redistribute soldiers. The leader already did that work.
            view._isInitialized = false;
            try
            {
                foreach (var slot in formations)
                {
                    if (slot.Slot < 0) continue;
                    var item = view._allFormations[slot.Slot];
                    if (slot.Class == DeploymentFormationClass.Unset) item.FormationClassSelector.SelectedIndex = 0;
                    else item.RefreshFormation(item.Formation, slot.Class, mustExist: true);
                }
            }
            finally
            {
                view._isInitialized = true;
            }
        }

        foreach (var formation in formations)
        {
            foreach (var id in formation.Agents ?? Array.Empty<Guid>())
            {
                if (!registry.TryGetAgentInfo(id, out var info) || info.Agent == null || !info.Agent.IsActive()) continue;
                if (formation.Slot == -1) info.Agent.Formation = null;
                else if ((int?)info.Agent.Formation?.FormationIndex != formation.Slot) assigner.Assign(info.Agent, formation.Slot);
            }
        }

        if (view == null) return;
        foreach (var item in view._allFormations) item.OnSizeChanged();
        view.RefreshWeights();
        view.OnUnitDeployed();
    }
}
