using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Network;
using Common.Util;
using GameInterface.Services.MapEvents.Messages.Start;
using Serilog;
using System;
using System.Collections.Concurrent;
using System.Threading;

namespace GameInterface.Services.MapEvents.Handlers;

/// <summary>The way a battle is being resolved, claimed per map event so the two modes stay mutually exclusive.</summary>
public enum BattleStartMode
{
    Mission = 0,
    Simulation = 1,
    Unclaimed = 2,
}

/// <summary>
/// Client-side blocking gate for starting a battle. The attack / send-troops consequence prefixes call
/// <see cref="RequestBlocking"/>, which asks the server to start the battle in the given mode and blocks the game
/// thread (pumping) until the server accepts or rejects. The server-side gate + setup lives in the mode handlers
/// (<see cref="BattleMissionStartHandler"/> for a live mission, <see cref="BattleSimulationRunHandler"/> for an auto-resolve);
/// each subscribes the shared <see cref="NetworkBattleStartRequest"/>, handles its own mode, and answers with
/// <see cref="NetworkBattleStartReply"/>. Mirrors <see cref="MapEventCreationCoordinator"/>'s blocking round trip.
/// </summary>
internal class BattleStartCoordinator : IHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleStartCoordinator>();

    /// <summary>Statically reachable so the (static) consequence prefixes can reach the DI-wired coordinator.</summary>
    internal static BattleStartCoordinator Instance { get; private set; }

    private readonly IMessageBroker messageBroker;
    private readonly INetwork network;
    private readonly ConcurrentDictionary<string, PendingRequest> pendingRequests = new();

    internal TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public BattleStartCoordinator(IMessageBroker messageBroker, INetwork network)
    {
        this.messageBroker = messageBroker;
        this.network = network;

        Instance = this;

        messageBroker.Subscribe<NetworkBattleStartReply>(Handle_NetworkBattleStartReply);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkBattleStartReply>(Handle_NetworkBattleStartReply);

        if (Instance == this) Instance = null;
    }

    /// <summary>
    /// [Client] Blocks until the server accepts or rejects starting the battle in <paramref name="mode"/> for the
    /// given map event, then returns whether it was accepted. Blocking the game thread is safe here:
    /// GameThread.WaitWhilePumping keeps draining the queue so the network thread (and the reply) still make progress.
    /// </summary>
    public bool RequestBlocking(BattleStartMode mode, string mapEventId, string attackerPartyId)
    {
        var requestId = Guid.NewGuid().ToString();
        var pending = new PendingRequest(mode, mapEventId);
        pendingRequests[requestId] = pending;

        var deadline = DateTime.UtcNow + ReplyTimeout;

        // On a client, SendAll targets the server (its only connected peer).
        network.SendAll(new NetworkBattleStartRequest(requestId, (int)mode, mapEventId, attackerPartyId));

        // A reply can also land right after the last look at it; that one counts.
        if (!GameThread.WaitWhilePumping(() => pending.Completed.IsSet, deadline) && pending.TryGiveUp())
        {
            // A simulation stays pending, so its late reply is still recognized. A mission needs nothing then, because the
            // server's start message opens it and a naval raid has already told the server that it won't open.
            if (mode != BattleStartMode.Simulation)
                pendingRequests.TryRemove(requestId, out _);

            Logger.Error("Timed out waiting for the server to accept the {Mode} battle start. MapEventId={MapEventId}", mode, mapEventId);
            return false;
        }

        return pending.Accepted;
    }

    /// <summary>[Server -&gt; Client] A mode handler answered; complete the matching blocking request.</summary>
    private void Handle_NetworkBattleStartReply(MessagePayload<NetworkBattleStartReply> payload)
    {
        var accepted = payload.What.Accepted;
        if (!pendingRequests.TryRemove(payload.What.RequestId, out var pending) || pending.TryAnswer(accepted))
            return;

        // Too late: the simulation waits for this client's rounds, but its window never opened.
        if (accepted && pending.Mode == BattleStartMode.Simulation)
        {
            Logger.Warning("The server accepted the battle simulation after this client stopped waiting; cancelling it. MapEventId={MapEventId}",
                pending.MapEventId);
            network.SendAll(new NetworkCancelBattleSimulation(pending.MapEventId, payload.What.RequestId));
        }
    }

    // The reply comes in on the network thread while the game thread waits or gives up, so exactly one of them wins.
    private sealed class PendingRequest
    {
        private readonly object gate = new();
        private bool gaveUp;

        public BattleStartMode Mode { get; }
        public string MapEventId { get; }
        public ManualResetEventSlim Completed { get; } = new(false);
        public bool Accepted { get; private set; }

        public PendingRequest(BattleStartMode mode, string mapEventId)
        {
            Mode = mode;
            MapEventId = mapEventId;
        }

        public bool TryAnswer(bool accepted)
        {
            lock (gate)
            {
                if (gaveUp)
                    return false;

                Accepted = accepted;
                Completed.Set();
                return true;
            }
        }

        public bool TryGiveUp()
        {
            lock (gate)
            {
                gaveUp = !Completed.IsSet;
                return gaveUp;
            }
        }
    }
}
