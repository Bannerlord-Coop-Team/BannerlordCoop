using Coop.Api.Messaging;
using ProtoBuf;

namespace E2E.TestAddon;

[ProtoContract(SkipConstructor = true)]
public readonly struct NetworkAddonEcho : ICommand
{
    [ProtoMember(1)]
    public readonly string Text;

    public NetworkAddonEcho(string text)
    {
        Text = text;
    }
}
