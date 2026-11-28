using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server -> Requester] Acknowledges a cancelled join whose party was not attached to that battle, so the client
/// clears its pending cancel without running battle-departure cleanup.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkBattleJoinCancelAcknowledged : ICommand
{
    [ProtoMember(1)]
    public readonly string PartyId;
    [ProtoMember(2)]
    public readonly string MapEventId;

    public NetworkBattleJoinCancelAcknowledged(string partyId, string mapEventId)
    {
        PartyId = partyId;
        MapEventId = mapEventId;
    }
}
