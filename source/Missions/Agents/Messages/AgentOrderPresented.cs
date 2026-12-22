using Coop.Api.Messaging;
using Missions.Agents.Packets;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Messages;

/// <summary>Publishes a completed local battle-order presentation after vanilla has accepted its gesture.</summary>
public sealed class AgentOrderPresented : IEvent
{
    public Agent Agent { get; }
    public string VoiceTypeId { get; }
    public OrderGestureData? Gesture { get; }

    public AgentOrderPresented(Agent agent, string voiceTypeId, OrderGestureData? gesture)
    {
        Agent = agent;
        VoiceTypeId = voiceTypeId;
        Gesture = gesture;
    }
}
