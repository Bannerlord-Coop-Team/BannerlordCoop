using Coop.Api.Messaging;
using ProtoBuf;

namespace Coop.Core.Client.Services.SiegeEvents.Messages;

/// <summary>
/// Requests a walls assault, or an attack on the camp of a specific siege.
/// </summary>
[ProtoContract(SkipConstructor = true)]
public record NetworkRequestSiegeAssault : ICommand
{
    [ProtoMember(1)]
    public string PartyId { get; }
    [ProtoMember(2)]
    public string SettlementId { get; }

    [ProtoMember(3)]
    public string ReliefSiegeId { get; }

    public NetworkRequestSiegeAssault(string partyId, string settlementId, string reliefSiegeId = null)
    {
        PartyId = partyId;
        SettlementId = settlementId;
        ReliefSiegeId = reliefSiegeId;
    }
}
