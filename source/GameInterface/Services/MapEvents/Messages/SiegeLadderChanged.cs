using Common.Messaging;
using TaleWorlds.MountAndBlade;

namespace GameInterface.Services.MapEvents.Messages;

/// <summary>A local ladder changed motion or entered a native state during its callback.</summary>
public record SiegeLadderChanged(SiegeLadder Ladder, SiegeLadder.LadderState? EnteredState = null) : IEvent;
