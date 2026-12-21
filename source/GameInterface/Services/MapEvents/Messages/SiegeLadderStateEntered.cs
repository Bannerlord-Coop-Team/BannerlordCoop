using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>A locally simulated ladder entered a native state before running its state callback.</summary>
public record SiegeLadderStateEntered(SiegeLadder Ladder) : IEvent;
