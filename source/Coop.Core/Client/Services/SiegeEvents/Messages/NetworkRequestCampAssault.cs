using Coop.Api.Messaging;
using ProtoBuf;

namespace Coop.Core.Client.Services.SiegeEvents.Messages;

/// <summary>
/// Requests an attack on the camp of a specific siege.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public record NetworkRequestCampAssault : ICommand
{
    [ProtoMember(1)]
    public string PartyId { get; }
    [ProtoMember(2)]
    public string SettlementId { get; }

    [ProtoMember(3)]
    public string SiegeId { get; }

    public NetworkRequestCampAssault(string partyId, string settlementId, string siegeId)
    {
        PartyId = partyId;
        SettlementId = settlementId;
        SiegeId = siegeId;
    }
}
