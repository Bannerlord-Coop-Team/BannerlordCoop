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
        messageBroker.Subscribe<NetworkRequestLocationFight>(Handle_Request);
        messageBroker.Subscribe<NetworkLocationFight>(Handle_NetworkLocationFight);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkLocationFightRoster>(Handle_Roster);
        messageBroker.Unsubscribe<NetworkRequestLocationFight>(Handle_Request);
        messageBroker.Unsubscribe<NetworkLocationFight>(Handle_NetworkLocationFight);
    }

    public void CatchUp(string instanceId, NetPeer requester)
    {
        // A catch-up spawn can have been sent before the death, on the independent mission channel.
        if (requester == null || !histories.TryGetValue(instanceId, out var history)) return;
        network.Send(requester, history.Snapshot(instanceId));
        if (history.Active != null) network.Send(requester, history.Active);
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

    private void Handle_Request(MessagePayload<NetworkRequestLocationFight> payload)
    {
        var request = payload.What;
        var sender = payload.Who as NetPeer;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetCurrentController(sender, out var controllerId)) return;

            var ready = hostRegistry.TryGet(request.InstanceId, out var assignment) &&
                (assignment.HostControllerId == controllerId || assignment.SuccessorControllerIds.Contains(controllerId));
            histories.TryGetValue(request.InstanceId, out var history);
            if (ready && history == null) history = History(request.InstanceId);
            var grant = history?.TryStart(request, controllerId, ready);
            if (grant != null)
            {
                BroadcastFight(assignment, grant);
                return;
            }

            Logger.Warning("[LocationFight] Refused {FightId} in {InstanceId} from {Controller}, ready {Ready}, active {Active}",
                request.FightId, request.InstanceId, controllerId, ready, history?.Active != null);
            network.Send(sender, new NetworkLocationFightRefused(request.FightId));
        }, context: nameof(Handle_Request));
    }

    private void Handle_NetworkLocationFight(MessagePayload<NetworkLocationFight> payload)
    {
        if (ModInformation.IsClient) return;
        var fight = payload.What;
        GameThread.RunSafe(() =>
        {
            if (!playerManager.TryGetCurrentController(payload.Who as NetPeer, out var controllerId) ||
                controllerId != fight.StarterId || !hostRegistry.TryGet(fight.InstanceId, out var assignment) ||
                !histories.TryGetValue(fight.InstanceId, out var history)) return;

            var result = history.Apply(fight);
            if (result != null) BroadcastFight(assignment, result);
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
