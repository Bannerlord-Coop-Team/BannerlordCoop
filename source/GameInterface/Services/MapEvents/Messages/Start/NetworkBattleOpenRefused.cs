using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>
/// [Client to server] Reports that this client opened no mission for a battle start, of any battle kind, so that start
/// won't get it in. The server releases the start's pending join instead of waiting for it to expire.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkBattleOpenRefused : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    /// <summary>The start's reservation, or empty for a naval raid, whose start names none.</summary>
    [ProtoMember(2)]
    public readonly Guid ReservationId;

    public NetworkBattleOpenRefused(string mapEventId, Guid reservationId)
    {
        MapEventId = mapEventId;
        ReservationId = reservationId;
    }
}
