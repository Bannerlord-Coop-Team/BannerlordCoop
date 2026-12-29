using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>A locally simulated ladder changed its animation mode or the number of agents operating it.</summary>
public record SiegeLadderMotionChanged(SiegeLadder Ladder) : IEvent;
