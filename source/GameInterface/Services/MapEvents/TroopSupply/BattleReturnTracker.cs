using Common.Logging;
using GameInterface.Services.MapEvents.TroopSupply.Messages;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.Core;

namespace GameInterface.Services.MapEvents.TroopSupply;

/// <summary>[Game thread] Keeps the battle open while a returning owner still has troops to field.</summary>
public interface IBattleReturnTracker
{
    void ApplyReserve(NetworkBattleTroopReserve message, IReadOnlyList<DroppedParty> dropped);
    bool HasPendingReturn(string mapEventId, BattleSideEnum side);
    void BufferReturningTroop(string mapEventId, BattleSideEnum side, string partyId, int seed);
    void ResolveReturningTroop(string mapEventId, BattleSideEnum side, string partyId, int seed, bool fielded);
    void EndReturn(string mapEventId, string controllerId);
    void ClearBattle(string mapEventId);
}

/// <inheritdoc cref="IBattleReturnTracker"/>
internal sealed class BattleReturnTracker : IBattleReturnTracker
{
    private static readonly ILogger Logger = LogManager.GetLogger<BattleReturnTracker>();
    private readonly Func<DateTime> utcNow;
    private readonly List<ReturningReserve> returns = new();

    /// <summary>One owner's parties on one side, even when a single refresh hands back several owners' troops.</summary>
    private sealed class ReturningReserve
    {
        public string MapEventId;
        public BattleSideEnum Side;
        public string ControllerId;
        public DateTime Deadline;
        // Unreceived troops only hold the side until the first troop fields.
        public readonly HashSet<(string PartyId, int Seed)> Waiting = new();
        // Received troops waiting for a slot still count, even in later batches.
        public readonly HashSet<(string PartyId, int Seed)> Buffered = new();
        public bool HasFielded;

        public bool IsEmpty => Waiting.Count == 0 && Buffered.Count == 0;
        public bool HasTroopsToField => Buffered.Count > 0 || (!HasFielded && Waiting.Count > 0);
    }

    public BattleReturnTracker(Func<DateTime> utcNow = null)
    {
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public void ApplyReserve(NetworkBattleTroopReserve message, IReadOnlyList<DroppedParty> dropped)
    {
        var side = (BattleSideEnum)message.Side;
        // A disconnect during loading can give the host its parties back before any mission departure.
        if (returns.Count > 0 && message.Parties.Length > 0)
        {
            var adopted = new HashSet<string>();
            foreach (var party in message.Parties) adopted.Add(party.PartyId);
            foreach (var pending in returns)
            {
                if (pending.MapEventId != message.MapEventId || pending.Side != side) continue;
                pending.Waiting.RemoveWhere(troop => adopted.Contains(troop.PartyId));
                pending.Buffered.RemoveWhere(troop => adopted.Contains(troop.PartyId));
            }
            returns.RemoveAll(pending => pending.IsEmpty);
        }

        if (message.RemoteOwners == null) return;
        foreach (var party in dropped)
        {
            if (party.UnfieldedSeeds.Length == 0 ||
                !message.RemoteOwners.TryGetValue(party.PartyId, out var owner)) continue;

            var pending = returns.Find(item => item.MapEventId == message.MapEventId &&
                item.Side == side && item.ControllerId == owner);
            if (pending == null)
            {
                pending = new ReturningReserve
                {
                    MapEventId = message.MapEventId,
                    Side = side,
                    ControllerId = owner,
                    Deadline = (utcNow() + BattleDeploymentConfig.JoinReservationTimeout)
                        .AddSeconds(Math.Max(0f, BattleDeploymentConfig.DeploymentTimeLimitSeconds)),
                };
                returns.Add(pending);
            }
            foreach (int seed in party.UnfieldedSeeds)
                pending.Waiting.Add((party.PartyId, seed));
        }
    }

    public bool HasPendingReturn(string mapEventId, BattleSideEnum side)
    {
        if (returns.Count == 0) return false;

        var now = utcNow();
        bool waiting = false;
        for (int i = returns.Count - 1; i >= 0; i--)
        {
            var pending = returns[i];
            if (pending.MapEventId != mapEventId || pending.Side != side) continue;
            if (now < pending.Deadline)
            {
                waiting |= pending.HasTroopsToField;
                continue;
            }

            returns.RemoveAt(i);
            if (pending.HasTroopsToField)
                Logger.Warning("[TroopSupply] Return timed out in battle {MapEventId} on {Side} for {Controller} with {Waiting} unreceived and {Buffered} buffered troops",
                    mapEventId, side, pending.ControllerId, pending.Waiting.Count, pending.Buffered.Count);
        }
        return waiting;
    }

    public void BufferReturningTroop(string mapEventId, BattleSideEnum side, string partyId, int seed)
    {
        foreach (var pending in returns)
            if (pending.MapEventId == mapEventId && pending.Side == side && pending.Waiting.Remove((partyId, seed)))
                pending.Buffered.Add((partyId, seed));
    }

    public void ResolveReturningTroop(string mapEventId, BattleSideEnum side, string partyId, int seed, bool fielded)
    {
        for (int i = 0; i < returns.Count; i++)
        {
            var pending = returns[i];
            if (pending.MapEventId != mapEventId || pending.Side != side) continue;
            if (!pending.Waiting.Remove((partyId, seed)) && !pending.Buffered.Remove((partyId, seed))) continue;

            pending.HasFielded |= fielded;
            if (pending.IsEmpty) returns.RemoveAt(i);
            return;
        }
    }

    public void EndReturn(string mapEventId, string controllerId) =>
        returns.RemoveAll(pending => pending.MapEventId == mapEventId && pending.ControllerId == controllerId);

    public void ClearBattle(string mapEventId) =>
        returns.RemoveAll(pending => pending.MapEventId == mapEventId);
}
