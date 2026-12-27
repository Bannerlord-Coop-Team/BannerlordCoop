using LiteNetLib;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Coop.Core.Server.Services.Instances;

/// <summary>[Server] The joins of every battle whose player hasn't entered its mission yet. Used on the game thread only.</summary>
public interface IBattleJoinLedger
{
    void AddJoin(PendingJoin join);

    bool HasJoins(string instanceId);

    /// <summary>Whether a player the server sends into the battle's mission hasn't entered it yet.</summary>
    bool IsAnyoneLoading(string instanceId);

    List<NetPeer> GetJoiningPeers(string instanceId);

    /// <summary>Removes one of the player's joins for the battle, or all of them without a reservation id.</summary>
    void RemoveJoins(string instanceId, string controllerId, Guid reservationId);

    /// <summary>Removes the joins that the player's entry from this start ends. They still answer any other start. An empty
    /// reservation id, which a naval raid sends, stands for the oldest start.</summary>
    void RemoveEnteredJoins(string instanceId, string controllerId, Guid reservationId);

    /// <summary>Removes the joins that a refused open of this peer ends and returns how many those were: none when the start
    /// it names is gone. An empty reservation id stands for the oldest start here too.</summary>
    int RemoveRefusedJoins(string instanceId, string controllerId, NetPeer peer, Guid reservationId);

    /// <summary>Removes and returns every join made through this peer.</summary>
    List<PendingJoin> RemoveJoinsOf(NetPeer peer);

    /// <summary>Removes and returns the joins that ran out by <paramref name="now"/>.</summary>
    List<PendingJoin> RemoveExpiredJoins(DateTime now);

    void ForgetJoins(string instanceId);
}

/// <inheritdoc cref="IBattleJoinLedger"/>
public class BattleJoinLedger : IBattleJoinLedger
{
    // In the order the server accepted them.
    private readonly List<PendingJoin> pendingJoins = new();

    public void AddJoin(PendingJoin join) => pendingJoins.Add(join);

    public bool HasJoins(string instanceId) => pendingJoins.Any(join => join.InstanceId == instanceId);

    // A player who joined the battle but still stands in the encounter menu is pending without loading.
    public bool IsAnyoneLoading(string instanceId) =>
        pendingJoins.Any(join => join.InstanceId == instanceId && join.EntersMission);

    public List<NetPeer> GetJoiningPeers(string instanceId) =>
        pendingJoins.Where(join => join.InstanceId == instanceId).Select(join => join.Peer).ToList();

    public void RemoveJoins(string instanceId, string controllerId, Guid reservationId) =>
        pendingJoins.RemoveAll(join => join.InstanceId == instanceId && join.ControllerId == controllerId &&
            (reservationId == Guid.Empty || join.ReservationId == reservationId));

    public void RemoveEnteredJoins(string instanceId, string controllerId, Guid reservationId) => RemoveAnsweredJoins(
        pendingJoins.FindAll(join => join.InstanceId == instanceId && join.ControllerId == controllerId), reservationId);

    // Only joins made through the sending peer, so a refusal never releases a join another connection holds.
    public int RemoveRefusedJoins(string instanceId, string controllerId, NetPeer peer, Guid reservationId)
    {
        var ownJoins = pendingJoins.FindAll(join => join.InstanceId == instanceId && join.ControllerId == controllerId &&
            ReferenceEquals(join.Peer, peer));
        // The player can have left the battle and joined it again from the menu since that start.
        if (reservationId != Guid.Empty && !ownJoins.Exists(join => join.ReservationId == reservationId))
            return 0;

        return RemoveAnsweredJoins(ownJoins, reservationId);
    }

    // An answer is for one start, so of the joins that load it ends only that start's: another one may still load.
    private int RemoveAnsweredJoins(List<PendingJoin> ownJoins, Guid reservationId)
    {
        var answered = ownJoins.Where(join => !join.EntersMission)
            .Concat(ownJoins.Where(join => join.EntersMission &&
                (reservationId == Guid.Empty || join.ReservationId == reservationId)).Take(1))
            .ToList();
        foreach (var join in answered)
            pendingJoins.Remove(join);

        return answered.Count;
    }

    public List<PendingJoin> RemoveJoinsOf(NetPeer peer) => RemoveWhere(join => ReferenceEquals(join.Peer, peer));

    public List<PendingJoin> RemoveExpiredJoins(DateTime now) => RemoveWhere(join => now >= join.ExpiresUtc);

    public void ForgetJoins(string instanceId) => pendingJoins.RemoveAll(join => join.InstanceId == instanceId);

    private List<PendingJoin> RemoveWhere(Predicate<PendingJoin> match)
    {
        var removed = pendingJoins.FindAll(match);
        pendingJoins.RemoveAll(match);
        return removed;
    }
}

/// <summary>An accepted join whose player hasn't entered the mission yet. One who only joined the battle still stands in the
/// encounter menu and isn't loading into it.</summary>
public record struct PendingJoin(string InstanceId, string ControllerId, Guid ReservationId, NetPeer Peer,
    DateTime ExpiresUtc, bool EntersMission);
