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
internal enum BattleStartMode
{
    Mission = 0,
    Simulation = 1,
    Unclaimed = 2,
}

/// <summary>
/// Client-side blocking gate for starting a battle. The attack / send-troops consequence prefixes call
/// <see cref="RequestBlocking"/>, which asks the server to start the battle in the given mode and blocks the game
/// thread (pumping) until the server accepts or rejects. The server-side gate + setup lives in the mode handlers
/// (<see cref="BattleHandler"/> for a live mission, <see cref="BattleSimulationRunHandler"/> for an auto-resolve);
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

    internal TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(5);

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
        var pending = new PendingRequest { Mode = mode };
        pendingRequests[requestId] = pending;

        try
        {
            var deadline = DateTime.UtcNow + RequestTimeout;

            // On a client, SendAll targets the server (its only connected peer).
            network.SendAll(new NetworkBattleStartRequest(requestId, (int)mode, mapEventId, attackerPartyId));

            if (!GameThread.WaitWhilePumping(() => pending.Completed.IsSet, deadline))
            {
                // The server may already have opened spectator scoreboards. Cancel before a retry can be sent.
                if (mode == BattleStartMode.Simulation)
                    network.SendAll(new NetworkCancelBattleSimulation(mapEventId, requestId));

                Logger.Error("Timed out waiting for the server to accept the {Mode} battle start. MapEventId={MapEventId} RequestId={RequestId}",
                    mode, mapEventId, requestId);
                return false;
            }

            return pending.Accepted;
        }
        finally
        {
            pendingRequests.TryRemove(requestId, out _);
        }
    }

    /// <summary>[Server -&gt; Client] A mode handler answered; complete the matching blocking request.</summary>
    private void Handle_NetworkBattleStartReply(MessagePayload<NetworkBattleStartReply> payload)
    {
        var reply = payload.What;
        if (!pendingRequests.TryGetValue(reply.RequestId, out var pending))
        {
            Logger.Warning("Received battle start reply for unknown or expired RequestId={RequestId} Accepted={Accepted}",
                reply.RequestId, reply.Accepted);
            return;
        }

        pending.Accepted = reply.Accepted;

        // Queue the simulation reply behind any cancellation so it can't close the retry's scoreboard.
        // Mission replies complete immediately so the menu consequence unwinds before the mission opens.
        if (pending.Mode == BattleStartMode.Simulation)
            GameThread.RunSafe(pending.Completed.Set);
        else
            pending.Completed.Set();
    }

    private sealed class PendingRequest
    {
        public BattleStartMode Mode { get; set; }
        public ManualResetEventSlim Completed { get; } = new(false);
        public bool Accepted { get; set; }
    }
}
