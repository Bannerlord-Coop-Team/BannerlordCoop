using Common.Messaging;
using ProtoBuf;
using System.Collections.Generic;

namespace GameInterface.Services.Party.Messages;

/// <summary>Checks the screen's starting xp against the server before a transfer spends it.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkRequestGarrisonRosterXp : ICommand
{
    [ProtoMember(1)]
    public readonly uint RosterId;

    [ProtoMember(2)]
    public readonly Dictionary<uint, int> XpByCharacter;

    public NetworkRequestGarrisonRosterXp(uint rosterId, Dictionary<uint, int> xpByCharacter)
    {
        RosterId = rosterId;
        XpByCharacter = xpByCharacter;
    }
}
