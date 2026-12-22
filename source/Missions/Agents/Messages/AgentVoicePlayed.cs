using Coop.Api.Messaging;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Messages;

/// <summary>
/// A local order presentation or a formation callout that can still use the original MakeVoice call.
/// </summary>
public sealed class AgentVoicePlayed : IEvent
{
    public Agent Agent { get; }
    public string VoiceTypeId { get; }
    public bool NativeVoiceSuppressed { get; }
    public bool Handled { get; set; }
    public OrderGestureData? Gesture { get; }

    public AgentVoicePlayed(Agent agent, string voiceTypeId, OrderGestureData? gesture) : this(agent, voiceTypeId)
    {
        NativeVoiceSuppressed = true;
        Gesture = gesture;
    }

    public AgentVoicePlayed(Agent agent, string voiceTypeId)
    {
        Agent = agent;
        VoiceTypeId = voiceTypeId;
    }
}
