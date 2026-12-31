using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MobileParties.Messages.Unstuck;

/// <summary>Unknown leaves client captivity alone when the server cannot confirm the hero or captor.</summary>
internal enum UnstuckCaptivity
{
    Unknown,
    Free,
    Held
}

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

    [ProtoMember(3)]
    public string HeroId { get; }

    [ProtoMember(4)]
    public string CaptorPartyId { get; }

    [ProtoMember(5)]
    public UnstuckCaptivity Captivity { get; }

    public NetworkPlayerUnstuckResult(string partyId, string[] actions, UnstuckCaptivity captivity, string heroId, string captorPartyId)
    {
        PartyId = partyId;
        Actions = actions;
        Captivity = captivity;
        HeroId = heroId;
        CaptorPartyId = captorPartyId;
    }
}
