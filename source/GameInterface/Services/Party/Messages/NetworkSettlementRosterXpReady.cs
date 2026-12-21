using Coop.Api.Messaging;
using ProtoBuf;
using System;

namespace GameInterface.Services.Party.Messages;

/// <summary>Sent after the absolute xp updates for this screen.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkSettlementRosterXpReady : IEvent
{
    [ProtoMember(1)]
    public readonly Guid RequestId;

    public NetworkSettlementRosterXpReady(Guid requestId)
    {
        RequestId = requestId;
    }
}
