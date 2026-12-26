using Coop.Api.Messaging;

namespace GameInterface.Services.Players.Messages;

/// <summary>Signals that every saved player registration has been restored.</summary>
public readonly struct SavedPlayerRegistrationsRestored : IEvent
{
}
