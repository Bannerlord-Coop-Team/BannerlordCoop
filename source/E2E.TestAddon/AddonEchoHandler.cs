using Coop.Api.Messaging;
using Coop.Api;
using System.Collections.Generic;

namespace E2E.TestAddon;

/// <summary>Records every <see cref="NetworkAddonEcho"/> this instance receives.</summary>
public class AddonEchoHandler : CoopHandler
{
    public List<string> Received { get; } = new List<string>();

    public AddonEchoHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread)
        : base(messageBroker, role, gameThread)
    {
        OnBoth<NetworkAddonEcho>(obj => Received.Add(obj.What.Text));
    }
}
