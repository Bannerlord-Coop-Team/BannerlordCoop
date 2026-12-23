using System;

namespace Coop.Api.Messaging
{
    /// <summary>Subscribes to messages for one session. Unsubscribe in Dispose.</summary>
    public interface IHandler : IDisposable
    {
    }
}
