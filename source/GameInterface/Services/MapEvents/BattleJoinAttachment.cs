using System;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents;

/// <summary>Identifies the server request during its synchronous native party attachment.</summary>
internal sealed class BattleJoinAttachment : IDisposable
{
    [ThreadStatic]
    private static BattleJoinAttachment current;

    private readonly BattleJoinAttachment previous;
    private readonly MapEvent mapEvent;
    private readonly PartyBase party;
    private readonly string requestId;

    public BattleJoinAttachment(MapEvent mapEvent, PartyBase party, string requestId)
    {
        previous = current;
        this.mapEvent = mapEvent;
        this.party = party;
        this.requestId = requestId;
        current = this;
    }

    public static string GetRequestId(MapEvent mapEvent, PartyBase party)
    {
        var attachment = current;
        if (attachment == null || !ReferenceEquals(attachment.mapEvent, mapEvent) ||
            !ReferenceEquals(attachment.party, party))
            return null;

        return attachment.requestId;
    }

    public void Dispose() => current = previous;
}
