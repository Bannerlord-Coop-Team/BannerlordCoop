using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Leave;

[ProtoContract]
internal readonly struct NetworkMapEventFinalizeAttempted : ICommand
{
    [ProtoMember(1)]
    public readonly string MapEventId;

    [ProtoMember(2)]
    public readonly bool OnlyIfSideEmpty;

    public NetworkMapEventFinalizeAttempted(string mapEventId, bool onlyIfSideEmpty = false)
    {
        MapEventId = mapEventId;
        OnlyIfSideEmpty = onlyIfSideEmpty;
    }
}
