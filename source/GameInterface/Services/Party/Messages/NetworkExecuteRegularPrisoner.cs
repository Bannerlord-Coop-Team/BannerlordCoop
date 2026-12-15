using Common.Messaging;
using ProtoBuf;

namespace GameInterface.Services.Party.Messages;

/// <summary>Asks the server to execute one regular prisoner of the sender's party.</summary>
[ProtoContract(SkipConstructor = true)]
internal readonly struct NetworkExecuteRegularPrisoner : ICommand
{
    [ProtoMember(1)]
    public readonly string CharacterId;

    public NetworkExecuteRegularPrisoner(string characterId)
    {
        CharacterId = characterId;
    }
}
