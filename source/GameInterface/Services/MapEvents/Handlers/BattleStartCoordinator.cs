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

    // Used on the network thread only.
    private PendingRequest lastAnswered;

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
        var pending = new PendingRequest { SimulatedMapEventId = mode == BattleStartMode.Simulation ? mapEventId : null };
        pendingRequests[requestId] = pending;

        try
        {
            var deadline = DateTime.UtcNow + ReplyTimeout;

            // On a client, SendAll targets the server (its only connected peer).
            network.SendAll(new NetworkBattleStartRequest(requestId, (int)mode, mapEventId, attackerPartyId));

            // Whoever takes the request out decides: a reply that did so just now still counts.
            if (GameThread.WaitWhilePumping(() => pending.Completed.IsSet, deadline) || !pendingRequests.TryRemove(requestId, out _))
            {
                pending.Completed.Wait();

                // The reply overtakes the queue. The end of a teammate's simulation that came in before it has to run first, or
                // it would close the window this reply opens.
                if (mode == BattleStartMode.Simulation)
                    GameThread.WaitWhilePumping(() => true, DateTime.UtcNow);

                return pending.Accepted;
            }

            Logger.Error("Timed out waiting for the server to accept the {Mode} battle start. MapEventId={MapEventId}", mode, mapEventId);

            // The server may still accept a simulation, which would wait for rounds from a window that never opens. Messages
            // keep their order, so this ends that simulation and never the player's next one. A mission needs nothing here: the
            // server's start message opens it, and a naval raid tells the server itself that it won't open.
            if (mode == BattleStartMode.Simulation)
                network.SendAll(new NetworkCancelBattleSimulation(mapEventId, startTimedOut: true));

            return false;
        }
        finally
        {
            pendingRequests.TryRemove(requestId, out _);
        }
    }

    /// <summary>[Server -&gt; Client] A mode handler answered; complete the matching blocking request.</summary>
    private void Handle_NetworkBattleStartReply(MessagePayload<NetworkBattleStartReply> payload)
    {
        if (pendingRequests.TryRemove(payload.What.RequestId, out var pending))
        {
            pending.Accepted = payload.What.Accepted;
            lastAnswered = pending;
            pending.Completed.Set();
        }
    }

    /// <summary>
    /// [Client] The server ended a simulation. Messages come in one after the other, so an end that follows the accept is that
    /// simulation's own. Its window may not be open yet, and then nothing would close it. Call this on the network thread
    /// before the end is queued. Once <see cref="RequestBlocking"/> has returned, it changes nothing anymore.
    /// </summary>
    public void TakeBackAccept(string mapEventId)
    {
        if (lastAnswered != null && lastAnswered.SimulatedMapEventId == mapEventId)
            lastAnswered.Accepted = false;
    }

    private sealed class PendingRequest
    {
        public volatile bool Accepted;
        public ManualResetEventSlim Completed { get; } = new(false);
        public string SimulatedMapEventId { get; set; }
    }
}
