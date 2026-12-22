using Coop.Api.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Education.Messages;

[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkEducationStageRejected : ICommand
{
    [ProtoMember(1)]
    public readonly uint ChildHandle;

    [ProtoMember(2)]
    public readonly EducationStageUpdateResult Reason;

    public NetworkEducationStageRejected(uint childHandle, EducationStageUpdateResult reason)
    {
        ChildHandle = childHandle;
        Reason = reason;
    }
}
