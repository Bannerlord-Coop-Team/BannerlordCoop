using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Party.Messages;

/// <summary>Requests starting xp for one opening of the garrison or dungeon screen.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkRequestGarrisonRosterXp : ICommand
{
    [ProtoMember(1)]
    public readonly uint RosterId;

    [ProtoMember(2)]
    public readonly uint RequestId;

    public NetworkRequestGarrisonRosterXp(uint rosterId, uint requestId)
    {
        RosterId = rosterId;
        RequestId = requestId;
    }
}
