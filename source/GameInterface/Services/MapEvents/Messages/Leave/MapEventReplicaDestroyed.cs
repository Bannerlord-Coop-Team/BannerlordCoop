using Common.Messaging;
using TaleWorlds.CampaignSystem.MapEvents;

namespace GameInterface.Services.MapEvents.Messages.Leave;

/// <summary>Published on the client after a replicated battle graph has been removed.</summary>
internal readonly record struct MapEventReplicaDestroyed(MapEvent MapEvent) : IEvent;
