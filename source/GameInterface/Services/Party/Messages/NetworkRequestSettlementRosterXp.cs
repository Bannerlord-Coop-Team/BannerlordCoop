using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace GameInterface.Services.Party.Messages;

/// <summary>Requests starting xp for one opening of the garrison or dungeon screen.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkRequestSettlementRosterXp : ICommand
{
    [ProtoMember(1)]
    public readonly uint RosterId;

    [ProtoMember(2)]
    public readonly Guid RequestId;

    public NetworkRequestSettlementRosterXp(uint rosterId, Guid requestId)
    {
        RosterId = rosterId;
        RequestId = requestId;
    }
}
