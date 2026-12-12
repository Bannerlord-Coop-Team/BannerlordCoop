using Common.Messaging;
using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.Party.Messages;

/// <summary>Absolute xp for the requested screen, including an empty reply when no regular troops remain.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkGarrisonRosterXp : IEvent
{
    [ProtoMember(1)]
    public readonly uint RequestId;

    [ProtoMember(2)]
    public readonly Dictionary<uint, int> XpByCharacter;

    public NetworkGarrisonRosterXp(uint requestId, Dictionary<uint, int> xpByCharacter)
    {
        RequestId = requestId;
        XpByCharacter = xpByCharacter;
    }
}
