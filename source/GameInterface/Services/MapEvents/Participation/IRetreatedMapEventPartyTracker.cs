using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Participation;

/// <summary>Tracks player parties that deliberately withdrew from an ongoing shared battle.</summary>
public interface IRetreatedMapEventPartyTracker
{
    void MarkRetreated(MapEvent mapEvent, PartyBase party);
    /// <summary>Counts the party in battle results without bringing its player back into the mission.</summary>
    void MarkFieldedByHost(MapEvent mapEvent, PartyBase party);
    /// <summary>Returns parties fielded in an abandoned mission to their withdrawn state.</summary>
    void ResetHostFieldedParties(MapEvent mapEvent);
    /// <summary>Clears the withdrawal when the player enters the mission or starts a simulation.</summary>
    void MarkReentered(MapEvent mapEvent, PartyBase party);
    /// <summary>Whether the party is still out of the fight.</summary>
    bool IsRetreated(MapEvent mapEvent, PartyBase party);
    /// <summary>Whether the player must ask to return, even if the host now fields the party.</summary>
    bool RequiresExplicitEntry(MapEvent mapEvent, PartyBase party);
    void Clear(MapEvent mapEvent);
}