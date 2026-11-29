using Common;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using System;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.SiegeEvents;

/// <summary>
/// Tracks the client's one deferred join_siege_event menu activation waiting for the server's involved-party snapshot,
/// sharing the pending join identity from <see cref="IBattleJoinRequestTracker"/>.
/// </summary>
public interface ISiegeJoinMenuDeferralTracker : IGameAbstraction
{
    /// <summary>Returns true when the current join_siege_event activation should wait for the snapshot, otherwise drops any stale deferral.</summary>
    bool TryDefer(PlayerEncounter currentEncounter, PartyBase mainParty);

    /// <summary>Decides what the snapshot for <paramref name="mapEvent"/> does with the deferred menu; keeps the deferral only for another map event or a main party that has not joined yet.</summary>
    SiegeJoinMenuDeferralResult Consume(MapEvent mapEvent, PlayerEncounter currentEncounter, PartyBase mainParty);

    /// <summary>Drops any pending deferral.</summary>
    void Clear();

    /// <summary>Drops the pending deferral only when it belongs to <paramref name="requestId"/>.</summary>
    void ClearFor(string requestId);
}

/// <summary>
/// Holds the deferred siege menu's encounter and the request identity it came from until the involved-party snapshot arrives.
/// </summary>
internal sealed class SiegeJoinMenuDeferralTracker : ISiegeJoinMenuDeferralTracker
{
    private readonly IBattleJoinRequestTracker joinRequests;
    private string deferredRequestId;
    private PlayerEncounter deferredEncounter;
    private MapEvent deferredMapEvent;

    public SiegeJoinMenuDeferralTracker(IBattleJoinRequestTracker joinRequests)
    {
        this.joinRequests = joinRequests;
    }

    /// <summary>Defers the activation when it belongs to the main party's waiting siege join that is not applied yet.</summary>
    public bool TryDefer(PlayerEncounter currentEncounter, PartyBase mainParty)
    {
        var mapEvent = currentEncounter?._mapEvent;
        if (mapEvent == null || !mapEvent.IsSiegeStyleJoin())
            return false;

        if (!joinRequests.TryGetWaiting(mainParty, out var pendingMapEvent, out var requestId) ||
            !ReferenceEquals(mapEvent, pendingMapEvent))
            return false;

        if (ReferenceEquals(mainParty.MapEvent, mapEvent))
        {
            Clear();
            return false;
        }

        deferredRequestId = requestId;
        deferredMapEvent = mapEvent;
        deferredEncounter = currentEncounter;
        return true;
    }

    /// <summary>Consumes the deferral once the main party is in <paramref name="mapEvent"/> under the same encounter.</summary>
    public SiegeJoinMenuDeferralResult Consume(MapEvent mapEvent, PlayerEncounter currentEncounter, PartyBase mainParty)
    {
        if (deferredEncounter == null || !ReferenceEquals(deferredMapEvent, mapEvent))
            return SiegeJoinMenuDeferralResult.None;

        if (!ReferenceEquals(currentEncounter, deferredEncounter))
        {
            Clear();
            return SiegeJoinMenuDeferralResult.DroppedForChangedEncounter;
        }

        if (!ReferenceEquals(mainParty?.MapEvent, mapEvent))
            return SiegeJoinMenuDeferralResult.None;

        Clear();
        return SiegeJoinMenuDeferralResult.Open;
    }

    /// <summary>Drops any pending deferral.</summary>
    public void Clear()
    {
        deferredRequestId = null;
        deferredEncounter = null;
        deferredMapEvent = null;
    }

    /// <summary>Drops the pending deferral only when it belongs to <paramref name="requestId"/>.</summary>
    public void ClearFor(string requestId)
    {
        if (!string.Equals(deferredRequestId, requestId, StringComparison.Ordinal))
            return;

        Clear();
    }
}

/// <summary>
/// What an involved-party snapshot should do about a deferred join_siege_event menu.
/// </summary>
public enum SiegeJoinMenuDeferralResult
{
    /// <summary>No deferred menu opens for this snapshot, so the caller takes its normal path; a deferral whose main party has not joined yet stays pending.</summary>
    None,

    /// <summary>The deferred menu should open now.</summary>
    Open,

    /// <summary>The deferral was dropped because the player's encounter changed, so the caller does nothing.</summary>
    DroppedForChangedEncounter,
}
