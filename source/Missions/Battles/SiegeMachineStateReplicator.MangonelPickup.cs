using Coop.Api.Messaging;
using Common;
using Missions.Agents.Messages;
using Missions.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

public partial class SiegeMachineStateReplicator
{
    private readonly Dictionary<Guid, NetworkMangonelAmmoPickup> localMangonelPickups = new();
    private readonly Dictionary<Guid, NetworkMangonelAmmoPickup> pendingMangonelPickups = new();
    private readonly Dictionary<Guid, NetworkMangonelAmmoPickup> decidedMangonelPickups = new();

    private void ClearMangonelPickups()
    {
        localMangonelPickups.Clear();
        pendingMangonelPickups.Clear();
        decidedMangonelPickups.Clear();
    }

    private void HandleMangonelAmmoPickup(MessagePayload<MangonelAmmoPickup> payload)
    {
        if (mangonelLoadsDisposed || Mission.Current == null) return;
        RefreshMachineCache();
        var agent = payload.What.Agent;
        var machine = payload.What.Machine;
        if (agent == null || machine == null || !agent.IsActive() || agent.Mission != Mission.Current ||
            !agentRegistry.IsLocallyControlled(agent) || !agentRegistry.TryGetAgentInfo(agent, out var info) ||
            info.CurrentAuthority != session.OwnControllerId ||
            !machinesById.TryGetValue(machine.Id.Id, out var current) || !ReferenceEquals(machine, current) ||
            !machine.AmmoPickUpPoints.Contains(payload.What.Point) || string.IsNullOrEmpty(session.InstanceId) ||
            string.IsNullOrEmpty(session.HostControllerId) || session.HostEpoch <= 0 ||
            localMangonelPickups.ContainsKey(info.AgentId)) return;
        var previousItem = agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item;
        if (ReferenceEquals(previousItem, machine.OriginalMissileItem)) return;
        var request = new NetworkMangonelAmmoPickup(session.InstanceId, Guid.NewGuid(), info.AgentId,
            info.CurrentAuthority, info.AuthorityRevision, info.SiegeEquipmentGrantRevision, machine.Id.Id,
            payload.What.Point.Id.Id, session.HostControllerId, session.HostEpoch, previousItemId: previousItem?.StringId);
        localMangonelPickups.Add(info.AgentId, request);
        if (session.IsLocalHost) ApplyMangonelPickup(request);
        else network.Send(session.HostControllerId, request);
    }

    private void HandleNetworkMangonelAmmoPickup(MessagePayload<NetworkMangonelAmmoPickup> payload)
    {
        GameThread.RunSafe(() =>
        {
            if (mangonelLoadsDisposed || Mission.Current == null) return;
            RefreshMachineCache();
            ApplyMangonelPickup(payload.What);
        });
    }

    private void TickMangonelPickups()
    {
        foreach (var request in new List<NetworkMangonelAmmoPickup>(pendingMangonelPickups.Values))
        {
            pendingMangonelPickups.Remove(request.AgentId);
            ApplyMangonelPickup(request);
        }
        foreach (var request in new List<NetworkMangonelAmmoPickup>(localMangonelPickups.Values))
        {
            if (request.HostEpoch != session.HostEpoch || request.HostControllerId != session.HostControllerId)
                localMangonelPickups.Remove(request.AgentId);
        }
    }

    internal void ApplyMangonelPickup(NetworkMangonelAmmoPickup request)
    {
        if (mangonelLoadsDisposed || Mission.Current == null || request == null ||
            request.RequestId == Guid.Empty || request.AgentId == Guid.Empty || request.GrantRevision < 0 ||
            string.IsNullOrEmpty(session.InstanceId) || request.BattleId != session.InstanceId ||
            string.IsNullOrEmpty(request.AgentOwner) || !Enum.IsDefined(typeof(MangonelPickupPhase), request.Phase) ||
            request.HostEpoch <= 0 || request.HostEpoch != session.HostEpoch ||
            request.HostControllerId != session.HostControllerId) return;

        if (!machinesById.TryGetValue(request.MachineId, out var usable))
        {
            BufferMangonelPickup(request);
            return;
        }
        if (!(usable is RangedSiegeWeapon machine) || BoulderAmmo(machine) < 0 ||
            !machine.AmmoPickUpPoints.Any(p => p.Id.Id == request.PointId)) return;

        if (request.Phase != MangonelPickupPhase.Request)
        {
            if (request.RemainingAmmo < 0) return;
            ApplyPickupDecision(request, machine);
            // Emptying the pile stops its users. Redirect the loader first, but never wait for it to register.
            ApplyBoulderSupply(machine, request.RemainingAmmo);
            return;
        }

        if (!agentRegistry.TryGetAgentInfo(request.AgentId, out var info) || request.AgentRevision > info.AuthorityRevision ||
            (request.AgentRevision == info.AuthorityRevision && request.GrantRevision > info.SiegeEquipmentGrantRevision))
        {
            BufferMangonelPickup(request);
            return;
        }
        if (!session.IsLocalHost || !IsCurrentPicker(request, info)) return;
        if (decidedMangonelPickups.TryGetValue(request.AgentId, out var previous))
        {
            if (previous.RequestId == request.RequestId)
            {
                network.Send(request.AgentOwner, previous);
                return;
            }
            if (previous.AgentRevision > request.AgentRevision ||
                (previous.AgentRevision == request.AgentRevision &&
                 (previous.GrantRevision > request.GrantRevision ||
                  (previous.GrantRevision == request.GrantRevision && previous.Phase == MangonelPickupPhase.Granted))))
                return;
        }
        // Shared ammunition stays host-owned like damage, independently of pilot simulation claims.
        bool granted = machine.AmmoCount > 0 && PickupSlotUnchanged(request, info);
        if (granted) machine.ConsumeAmmo();
        var decision = request.Decide(granted, machine.AmmoCount);
        decidedMangonelPickups[request.AgentId] = decision;
        network.SendAll(decision);
        ApplyMangonelPickup(decision);
    }

    private void ApplyPickupDecision(NetworkMangonelAmmoPickup request, RangedSiegeWeapon machine)
    {
        if (!localMangonelPickups.TryGetValue(request.AgentId, out var local) ||
            local.RequestId != request.RequestId) return;
        if (!agentRegistry.TryGetAgentInfo(request.AgentId, out var info) || request.AgentRevision > info.AuthorityRevision)
        {
            BufferMangonelPickup(request);
            return;
        }
        localMangonelPickups.Remove(request.AgentId);
        if (request.Phase != MangonelPickupPhase.Granted || !IsCurrentPicker(request, info) ||
            !agentRegistry.IsLocallyControlled(info.Agent) || !PickupSlotUnchanged(local, info)) return;

        var agent = info.Agent;
        var weapon = machine is Trebuchet
            ? new MissionWeapon(machine.OriginalMissileItem, null, null)
            : new MissionWeapon(machine.OriginalMissileItem, null, null, 1);
        agent.EquipWeaponToExtraSlotAndWield(ref weapon);
        if (!ReferenceEquals(agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item, machine.OriginalMissileItem)) return;
        if (info.SiegeEquipmentGrantRevision == request.GrantRevision)
            messageBroker.Publish(this, new LadderForkGranted(agent));
        if (!session.IsLocalHost) SendLoaderToLoadPoint(agent, machine);
    }

    // A remote loader can already be heading back to the pile after reaching the load point empty-handed.
    private static void SendLoaderToLoadPoint(Agent agent, RangedSiegeWeapon machine)
    {
        if (!CanRedirectLoader(agent, machine)) return;
        if (machine.AmmoPickUpPoints.Any(point => point.UserAgent == agent || point.MovingAgent == agent))
            agent.StopUsingGameObject(isSuccessful: true, Agent.StopUsingGameObjectFlags.DoNotWieldWeaponAfterStoppingUsingGameObject);
        agent.AIMoveToGameObjectEnable(machine.LoadAmmoStandingPoint, machine, machine.Ai.GetScriptedFrameFlags(agent));
    }

    internal static bool CanRedirectLoader(Agent agent, RangedSiegeWeapon machine)
    {
        var load = machine.LoadAmmoStandingPoint;
        return machine.ReloaderAgent == agent && agent.Detachment == machine && agent.IsAIControlled &&
            !load.IsDeactivated && !load.HasUser && !load.HasAIMovingTo;
    }

    private void BufferMangonelPickup(NetworkMangonelAmmoPickup request)
    {
        if (pendingMangonelPickups.TryGetValue(request.AgentId, out var pending) &&
            (pending.AgentRevision > request.AgentRevision ||
             (pending.AgentRevision == request.AgentRevision && pending.GrantRevision > request.GrantRevision))) return;
        if (pendingMangonelPickups.Count < 64 || pendingMangonelPickups.ContainsKey(request.AgentId))
            pendingMangonelPickups[request.AgentId] = request;
    }

    private static bool IsCurrentPicker(NetworkMangonelAmmoPickup request, CoopAgentInfo info) =>
        info.Agent != null && info.Agent.Mission == Mission.Current && info.Agent.IsActive() &&
        info.CurrentAuthority == request.AgentOwner && info.AuthorityRevision == request.AgentRevision;

    private static bool PickupSlotUnchanged(NetworkMangonelAmmoPickup request, CoopAgentInfo info) =>
        info.SiegeEquipmentGrantRevision == request.GrantRevision &&
        info.Agent.Equipment[EquipmentIndex.ExtraWeaponSlot].Item?.StringId == request.PreviousItemId;

    private static void ApplyBoulderSupply(RangedSiegeWeapon machine, int remaining)
    {
        // A delayed snapshot cannot replenish a finite supply already exhausted by an approval.
        if (remaining >= 0 && remaining < BoulderAmmo(machine))
            machine.SetAmmo(remaining);
    }
}
