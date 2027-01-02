using Coop.Api.Messaging;
using ProtoBuf;

namespace Coop.Core.Server.Services.SiegeEvents.Messages;

/// <summary>Why the requester can no longer order a siege assault.</summary>
public enum SiegeAssaultDeniedReason
{
    NotInCamp,
    NotCampLeader,
}

/// <summary>Sent only to the besieger whose assault order was refused.</summary>
[ProtoContract(SkipConstructor = true)]
public record NetworkSiegeAssaultDenied : IEvent
{
    [ProtoMember(1)]
    public SiegeAssaultDeniedReason Reason { get; }

    public NetworkSiegeAssaultDenied(SiegeAssaultDeniedReason reason)
    {
        Reason = reason;
    }
}
