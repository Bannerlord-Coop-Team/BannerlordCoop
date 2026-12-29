using Coop.Api.Messaging;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>Published after startup releases loaded battle participants, before clients can join.</summary>
internal readonly struct LoadedMapEventsCleaned : IEvent
{
}
