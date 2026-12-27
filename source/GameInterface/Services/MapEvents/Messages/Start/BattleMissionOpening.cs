using Coop.Api.Messaging;
using System;

namespace GameInterface.Services.MapEvents.Messages.Start;

/// <summary>[Client, local] This client is about to open the mission of a battle start. <see cref="ReservationId"/> is that
/// start's, so the entry can name it. An empty one takes it back when no mission opened.</summary>
public record BattleMissionOpening(Guid ReservationId) : IEvent;
