using GameInterface.Services.MapEvents.Handlers;
using System.Collections.Generic;

namespace GameInterface.Services.MapEvents;

/// <summary>
/// [Server] Authoritative gate that keeps a map event in a single battle-resolution mode: the first player to start
/// a live mission OR an auto-resolve simulation claims the event, and the other mode is refused until the claim is
/// released. A mission claim ends when its mission instance becomes empty; either claim ends when the event
/// finalizes. The client-side <c>BattleModeEncounterOptionsPatch</c> greys the menu out for UX; this is the backstop
/// that wins the race when two clients act within the broadcast latency window.
/// </summary>
/// <remarks>
/// Server-only state. Keyed by map-event object-manager id, so concurrent battles on different events are
/// independent. Accessed from both the network thread (request handlers) and the game thread, so guarded by a lock.
/// </remarks>
internal static class ServerBattleModeArbiter
{
    private enum Mode { Mission, Simulation }

    private static readonly object lockObj = new();
    private static readonly Dictionary<string, (Mode Mode, string InitiatingPartyId)> claims = new();

    /// <summary>
    /// Try to claim the event for a live mission. Succeeds if the event is unclaimed or already a mission (another
    /// player joining the same mission); fails only if an auto-resolve simulation already owns the event.
    /// </summary>
    public static bool TryClaimMission(string mapEventId) => TryClaimMission(mapEventId, out _);

    /// <summary>
    /// Try to claim the event for a live mission and report whether this request created the claim rather than
    /// joining an existing mission.
    /// </summary>
    public static bool TryClaimMission(string mapEventId, out bool isNewClaim) =>
        TryClaim(mapEventId, Mode.Mission, out isNewClaim);

    /// <summary>Records the first party to prepare a mission start, or returns the one already recorded.</summary>
    public static bool TryRecordMissionInitiator(string mapEventId, string requestingPartyId, out string initiatingPartyId)
    {
        initiatingPartyId = null;
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            if (!claims.TryGetValue(mapEventId, out var current) || current.Mode != Mode.Mission)
                return false;

            initiatingPartyId = current.InitiatingPartyId ?? requestingPartyId;
            claims[mapEventId] = (Mode.Mission, initiatingPartyId);
            return true;
        }
    }

    /// <summary>
    /// Try to claim the event for an auto-resolve simulation. Succeeds if the event is unclaimed or already a
    /// simulation; fails only if a live mission already owns the event.
    /// </summary>
    public static bool TryClaimSimulation(string mapEventId) => TryClaim(mapEventId, Mode.Simulation, out _);

    /// <summary>
    /// True while either resolution mode owns the event. Read-only: lets side-effectful actions that would
    /// conclude the battle under the mode's players (e.g. a menu surrender) be refused without disturbing
    /// the claim.
    /// </summary>
    public static bool IsClaimed(string mapEventId)
    {
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            return claims.ContainsKey(mapEventId);
        }
    }

    /// <summary>Read the current mode without changing its claim.</summary>
    public static bool TryGetMode(string mapEventId, out BattleStartMode mode)
    {
        mode = BattleStartMode.Unclaimed;
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            if (!claims.TryGetValue(mapEventId, out var current))
                return false;

            mode = current.Mode == Mode.Mission
                ? BattleStartMode.Mission
                : BattleStartMode.Simulation;
            return true;
        }
    }

    /// <summary>True while the event has been accepted for live-mission resolution.</summary>
    public static bool IsMissionClaimed(string mapEventId)
    {
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            return claims.TryGetValue(mapEventId, out var claim) && claim.Mode == Mode.Mission;
        }
    }

    private static bool TryClaim(string mapEventId, Mode mode, out bool isNewClaim)
    {
        isNewClaim = false;
        if (mapEventId == null) return true;

        lock (lockObj)
        {
            if (claims.TryGetValue(mapEventId, out var current))
                return current.Mode == mode;

            claims[mapEventId] = (mode, null);
            isNewClaim = true;
            return true;
        }
    }

    /// <summary>
    /// Release a live-mission claim after the final mission member leaves. Returns false when the event is unclaimed
    /// or already belongs to a simulation, so a duplicate mission departure cannot clear a newer simulation claim.
    /// </summary>
    /// <param name="mapEventId">The map event's registry id.</param>
    /// <param name="requireInitiator">For pending join cancellation, leave claims still preparing their first start intact.</param>
    public static bool ReleaseMission(string mapEventId, bool requireInitiator = false)
    {
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            if (!claims.TryGetValue(mapEventId, out var current) || current.Mode != Mode.Mission ||
                (requireInitiator && current.InitiatingPartyId == null))
                return false;

            claims.Remove(mapEventId);
            return true;
        }
    }

    /// <summary>Release the event so a later, unrelated battle on it (or a reused id) starts unclaimed.</summary>
    public static void Release(string mapEventId)
    {
        if (mapEventId == null) return;

        lock (lockObj)
        {
            claims.Remove(mapEventId);
        }
    }

    /// <summary>
    /// Drops every claim. For session/test-environment boundaries: object-manager ids restart
    /// there, so a claim held under a stale id would gate an unrelated future battle that reuses it.
    /// </summary>
    public static void Reset()
    {
        lock (lockObj)
        {
            claims.Clear();
        }
    }

    /// <summary>
    /// Prevents cancellation cleanup from accidentally releasing a different battle mode.
    /// </summary>
    public static bool ReleaseSimulation(string mapEventId)
    {
        if (mapEventId == null) return false;

        lock (lockObj)
        {
            if (!claims.TryGetValue(mapEventId, out var current) || current.Mode != Mode.Simulation) return false;
            
            claims.Remove(mapEventId);
            return true;
        }
    }
}
