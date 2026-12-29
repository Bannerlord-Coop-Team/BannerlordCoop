using Common;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Extensions;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.SiegeEvents;

/// <summary>Defers the client's siege join menu until the server's involved party snapshot arrives.</summary>
public interface ISiegeJoinMenuDeferralTracker : IGameAbstraction
{
    /// <summary>Returns true when the current join_siege_event activation, or the switch to encounter after a Join click, should wait for the snapshot. Drops the deferral if the main party already joined.</summary>
    bool TryDefer(PlayerEncounter currentEncounter, PartyBase mainParty);

    /// <summary>Returns true when the snapshot can open the deferred menu. Drops a deferral whose encounter changed.</summary>
    bool TryConsume(MapEvent mapEvent, PlayerEncounter currentEncounter, PartyBase mainParty);

    /// <summary>Drops any pending deferral.</summary>
    void Clear();
}

/// <summary>
/// Holds the deferred siege menu's encounter until the involved-party snapshot arrives.
/// </summary>
internal sealed class SiegeJoinMenuDeferralTracker : ISiegeJoinMenuDeferralTracker
{
    private readonly IBattleJoinRequestTracker joinRequests;
    // Menu callbacks run on the game thread; session disposal can clear the deferral.
    private volatile PlayerEncounter deferredEncounter;

    public SiegeJoinMenuDeferralTracker(IBattleJoinRequestTracker joinRequests)
    {
        this.joinRequests = joinRequests;
    }

    /// <summary>Defers the activation or Join-click switch when it belongs to the main party's waiting siege join that is not applied yet.</summary>
    public bool TryDefer(PlayerEncounter currentEncounter, PartyBase mainParty)
    {
        var mapEvent = currentEncounter?._mapEvent;
        if (mapEvent == null || !mapEvent.IsSiegeStyleJoin())
            return false;

        if (!joinRequests.TryGetPendingJoin(mainParty, out var request) ||
            !request.IsInOriginalEncounter(currentEncounter))
            return false;

        if (ReferenceEquals(mainParty.MapEvent, mapEvent))
        {
            deferredEncounter = null;
            return false;
        }

        deferredEncounter = currentEncounter;
        return true;
    }

    /// <summary>Consumes the deferral once the main party is in <paramref name="mapEvent"/> under the same encounter.</summary>
    public bool TryConsume(MapEvent mapEvent, PlayerEncounter currentEncounter, PartyBase mainParty)
    {
        var pending = deferredEncounter;
        if (pending == null || !ReferenceEquals(pending._mapEvent, mapEvent))
            return false;

        if (!ReferenceEquals(currentEncounter, pending))
        {
            deferredEncounter = null;
            return false;
        }

        // Another party's join can send this battle's snapshot before ours. A later snapshot opens the menu.
        if (!ReferenceEquals(mainParty.MapEvent, mapEvent))
            return false;

        deferredEncounter = null;
        return true;
    }

    /// <summary>Drops any pending deferral.</summary>
    public void Clear() => deferredEncounter = null;
}
