using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MobileParties.Messages.Unstuck;

/// <summary>
/// Server report of a <see cref="NetworkRequestPlayerUnstuck"/>: one line per exit it applied,
/// failed, or skipped. The requesting client uses its arrival to clear the local-only encounter and
/// menu state the server cannot see.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkPlayerUnstuckResult : IEvent
{
    [ProtoMember(1)]
    public string PartyId { get; }

    /// <summary>Protobuf round-trips an empty array as null; consumers must null-guard.</summary>
    [ProtoMember(2)]
    public string[] Actions { get; }

    /// <summary>Null when the server could not determine the hero's captivity.</summary>
    [ProtoMember(3)]
    public string HeroId { get; }

    /// <summary>For a known hero, null means the server has released them.</summary>
    [ProtoMember(4)]
    public string CaptorPartyId { get; }

    public NetworkPlayerUnstuckResult(string partyId, string[] actions, string heroId = null, string captorPartyId = null)
    {
        PartyId = partyId;
        Actions = actions;
        HeroId = heroId;
        CaptorPartyId = captorPartyId;
    }
}
