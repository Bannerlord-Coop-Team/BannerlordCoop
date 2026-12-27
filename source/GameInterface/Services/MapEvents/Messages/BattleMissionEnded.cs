using Coop.Api.Messaging;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>The local battle controller is being disposed, including aborted missions.</summary>
public record BattleMissionEnded(string MapEventId) : IEvent;
