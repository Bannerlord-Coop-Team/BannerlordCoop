using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Armies.Messages;

/// <summary>
/// Command to abandon an army
/// </summary>
[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkAbandonArmy : ICommand
{
    [ProtoMember(1)]
    public readonly string ArmyId;
    [ProtoMember(2)]
    public readonly string MobilePartyId;

    public NetworkAbandonArmy(string armyId, string mobilePartyId)
    {
        ArmyId = armyId;
        MobilePartyId = mobilePartyId;
    }
}
