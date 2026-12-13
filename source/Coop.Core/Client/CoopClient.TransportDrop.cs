#if DEBUG
using System.Threading;

namespace Coop.Core.Client;

/// <summary>Lets the debug command drop the client connection while leaving the mission open.</summary>
public interface IClientTransportDrop
{
    /// <summary>Requests that the next poll stop the transport. Returns false without a connected peer or when a drop is pending.</summary>
    bool TryRequestTransportDrop();
}

public partial class CoopClient : IClientTransportDrop
{
    private int transportDropRequested;

    /// <inheritdoc />
    public bool TryRequestTransportDrop()
    {
        if (netManager.ConnectedPeersCount == 0) return false;

        return Interlocked.CompareExchange(ref transportDropRequested, 1, 0) == 0;
    }
}
#endif
