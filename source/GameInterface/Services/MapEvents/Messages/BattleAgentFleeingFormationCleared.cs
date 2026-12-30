using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>Local notification that the native fleeing callback cleared an agent's formation.</summary>
public record BattleAgentFleeingFormationCleared(Agent Agent) : IEvent;
