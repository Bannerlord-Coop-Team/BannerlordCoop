using Common;
using Common.Logging;
using Common.Network;
using Coop.Api.Messaging;
using GameInterface.Services.Locations.Hosting;
using GameInterface.Services.Players;
using LiteNetLib;
using Missions.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Missions.Locations;

internal interface ILocationFightService
{
    void CatchUp(string instanceId, NetPeer requester);
    void Depart(string instanceId, string controllerId, bool isInstanceEmpty);
}

/// <summary>Admits one starter per occupied location and relays the latest fight to its members.</summary>
internal sealed class LocationFightService : ILocationFightService, IDisposable
{
    private static readonly ILogger Logger = LogManager.GetLogger<LocationFightService>();
    private readonly Dictionary<string, LocationFightHistory> histories = new();
    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly IPlayerManager playerManager;
    private readonly ILocationHostRegistry hostRegistry;

    public LocationFightService(IMessageBroker messageBroker, INetwork network,
        IPlayerManager playerManager, ILocationHostRegistry hostRegistry)
    {
        this.messageBroker = messageBroker;
        this.network = network;
        this.playerManager = playerManager;
        this.hostRegistry = hostRegistry;
        messageBroker.Subscribe<NetworkLocationFightRoster>(Handle_Roster);
        messageBroker.Subscribe<NetworkLocationFight>(Handle_NetworkLocationFight);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkLocationFightRoster>(Handle_Roster);
        messageBroker.Unsubscribe<NetworkLocationFight>(Handle_NetworkLocationFight);
    }

    public void CatchUp(string instanceId, NetPeer requester)
    {
        // A catch-up spawn can have been sent before the death, on the independent mission channel.
        if (requester == null || !histories.TryGetValue(instanceId, out var history)) return;
        network.Send(requester, history.Snapshot(instanceId));
        if (history.Active != null) network.Send(requester, history.Active.WithState(LocationFightState.Start));
    }

    public void Depart(string instanceId, string controllerId, bool isInstanceEmpty)
    {
        // The last player can still be loading after the host has gone.
        if (isInstanceEmpty)
        {
            histories.Remove(instanceId);
            return;
        }

        if (histories.TryGetValue(instanceId, out var history) && history.Active?.StarterId == controllerId &&
            hostRegistry.TryGet(instanceId, out var assignment))
            BroadcastFight(assignment, history.Cancel());
    }

    private LocationFightHistory History(string instanceId)
    {
        if (!histories.TryGetValue(instanceId, out var history))
            histories[instanceId] = history = new LocationFightHistory();
        return history;
    }

    private void Handle_Roster(MessagePayload<NetworkLocationFightRoster> payload)
    {
        if (ModInformation.IsClient) return;
        var roster = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetCurrentController(payload.Who as NetPeer, out var sender) ||
                !hostRegistry.TryGet(roster.InstanceId, out var assignment) || assignment.HostControllerId != sender) return;

            var history = History(roster.InstanceId);
            history.Populate(roster.Members);
            var snapshot = history.Snapshot(roster.InstanceId);
            if (playerManager.TryGetPeer(sender, out var host)) network.Send(host, snapshot);
            foreach (var id in assignment.SuccessorControllerIds)
                if (playerManager.TryGetPeer(id, out var peer)) network.Send(peer, snapshot);
        }, context: nameof(Handle_Roster));
    }

    private void Handle_NetworkLocationFight(MessagePayload<NetworkLocationFight> payload)
    {
        if (ModInformation.IsClient) return;

        var fight = payload.What;
        var sender = payload.Who as NetPeer;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetCurrentController(sender, out var controllerId) ||
                controllerId != fight.StarterId) return;

            string instanceId = fight.InstanceId;
            bool ready = hostRegistry.TryGet(instanceId, out var assignment) &&
                (assignment.HostControllerId == controllerId || assignment.SuccessorControllerIds.Contains(controllerId));
            var history = History(instanceId);
            var result = history.Apply(fight, ready);
            if (result == null) return;
            if (result.State == LocationFightState.Denied)
            {
                Logger.Warning("[LocationFight] Refused {FightId} in {InstanceId} from {Controller}, ready {Ready}, active {Active}",
                    fight.FightId, instanceId, controllerId, ready, history.Active != null);
                network.Send(sender, result);
                return;
            }

            BroadcastFight(assignment, result);
        }, context: nameof(Handle_NetworkLocationFight));
    }

    private void BroadcastFight(LocationHostAssignment assignment, NetworkLocationFight fight)
    {
        void SendTo(string id)
        {
            if (id == fight.StarterId && fight.State != LocationFightState.Start) return;
            if (playerManager.TryGetPeer(id, out var peer)) network.Send(peer, fight);
        }

        SendTo(assignment.HostControllerId);
        foreach (var id in assignment.SuccessorControllerIds) SendTo(id);

        if (fight.State != LocationFightState.Progress)
            Logger.Information("[LocationFight] {FightId} in {InstanceId} {State}", fight.FightId, fight.InstanceId, fight.State);
    }
}
