using Coop.Api.Messaging;
using System.Collections.Generic;

namespace E2E.TestAddon;

/// <summary>Records every <see cref="NetworkAddonEcho"/> this instance receives.</summary>
public class AddonEchoHandler : IHandler
{
    private readonly IMessageBroker messageBroker;

    public List<string> Received { get; } = new List<string>();

    public AddonEchoHandler(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
        messageBroker.Subscribe<NetworkAddonEcho>(Handle_NetworkAddonEcho);
    }

    public void Dispose()
    {
        messageBroker.Unsubscribe<NetworkAddonEcho>(Handle_NetworkAddonEcho);
    }

    private void Handle_NetworkAddonEcho(MessagePayload<NetworkAddonEcho> obj)
    {
        Received.Add(obj.What.Text);
    }
}
