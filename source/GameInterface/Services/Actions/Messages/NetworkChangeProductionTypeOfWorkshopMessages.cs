using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Actions.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct ChangeProductionTypeOfWorkshop : ICommand
{
    [ProtoMember(1)]
    public readonly string WorkshopId;

    [ProtoMember(2)]
    public readonly string WorkshopTypeId;

    [ProtoMember(3)]
    public readonly string ExpectedWorkshopTypeId;

    public ChangeProductionTypeOfWorkshop(
        string workshopId,
        string workshopTypeId,
        string expectedWorkshopTypeId)
    {
        WorkshopId = workshopId;
        WorkshopTypeId = workshopTypeId;
        ExpectedWorkshopTypeId = expectedWorkshopTypeId;
    }
}
