using Coop.Api.Messaging;

namespace Coop.Core.Client.Messages;

/// <summary>A loading server refused the connection with its boot progress from 0 through 100; the client retries.</summary>
public class ServerLoadProgressReceived : IEvent
{
    public byte Progress { get; }

    public ServerLoadProgressReceived(byte progress)
    {
        Progress = progress;
    }
}
