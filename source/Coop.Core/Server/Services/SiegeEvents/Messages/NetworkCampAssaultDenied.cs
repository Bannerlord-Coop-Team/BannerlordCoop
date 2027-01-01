using Coop.Api.Messaging;
using ProtoBuf;

namespace Coop.Core.Server.Services.SiegeEvents.Messages;

public enum CampAssaultDeniedReason
{
    SiegeChanged,
    OutOfRange,
}

/// <summary>Only the party that tried to attack the camp needs the reason.</summary>
[ProtoContract(SkipConstructor = true)]
public record NetworkCampAssaultDenied : IEvent
{
    [ProtoMember(1)]
    public CampAssaultDeniedReason Reason { get; }

    public NetworkCampAssaultDenied(CampAssaultDeniedReason reason)
    {
        Reason = reason;
    }
}
