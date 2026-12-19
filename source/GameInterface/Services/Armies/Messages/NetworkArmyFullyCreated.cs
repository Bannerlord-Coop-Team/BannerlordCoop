using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Armies.Messages;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkArmyFullyCreated : ICommand
{
    [ProtoMember(1)]
    public readonly string ArmyId;

    public NetworkArmyFullyCreated(string armyId)
    {
        ArmyId = armyId;
    }
}
