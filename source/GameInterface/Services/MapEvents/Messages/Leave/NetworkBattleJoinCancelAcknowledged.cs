using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>
/// [Server -> Requester] Finishes a cancelled battle join keyed by its original request id, sent after any
/// departure broadcast or immediately when the join never attached or removal failed.
/// </summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkBattleJoinCancelAcknowledged : ICommand
{
    [ProtoMember(1)]
    public readonly string RequestId;
    [ProtoMember(2)]
    public readonly bool Succeeded;

    public NetworkBattleJoinCancelAcknowledged(string requestId, bool succeeded = true)
    {
        RequestId = requestId;
        Succeeded = succeeded;
    }
}
