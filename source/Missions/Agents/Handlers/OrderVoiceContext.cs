using Coop.Api.Messaging;
using Missions.Agents.Messages;
using System;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IOrderVoiceContext
{
    bool IsActive { get; }
    IDisposable BeginOrder(Agent issuer, OrderGestureData? inputs, bool capture);
    void Enter();
    void Exit();
    bool TryCaptureVoice(Agent issuer, string voiceTypeId);
    void RecordAcceptance(bool accepted);
    void PublishVoice(Agent issuer, AgentVoicePlayed voice);
    void CompleteOrder(IDisposable scope, Exception exception);
}

/// <summary>Holds one vanilla order's voice and accepted gesture while its nested calls run.</summary>
public sealed class OrderVoiceContext : IOrderVoiceContext
{
    [ThreadStatic]
    private static int contextDepth;

    [ThreadStatic]
    private static OrderScope current;

    private readonly IMessageBroker messageBroker;

    public OrderVoiceContext(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public bool IsActive => contextDepth > 0;

    public IDisposable BeginOrder(Agent issuer, OrderGestureData? inputs, bool capture)
    {
        OrderScope previous = current;
        contextDepth++;
        current = capture ? new OrderScope(previous, issuer, inputs, contextDepth, true) : null;
        return current ?? new OrderScope(previous, issuer, null, contextDepth, false);
    }

    public void Enter()
    {
        contextDepth++;
    }

    public void Exit()
    {
        contextDepth--;
    }

    public bool TryCaptureVoice(Agent issuer, string voiceTypeId)
    {
        if (current == null || current.Issuer != issuer || current.Depth != contextDepth)
            return false;

        current.VoiceTypeId = voiceTypeId;
        return true;
    }

    public void RecordAcceptance(bool accepted)
    {
        if (accepted && current != null)
            current.Accepted = true;
    }

    public void PublishVoice(Agent issuer, AgentVoicePlayed voice)
    {
        messageBroker.Publish(issuer, voice);
    }

    public void CompleteOrder(IDisposable scope, Exception exception)
    {
        if (!(scope is OrderScope order)) return;

        current = order.Previous;
        contextDepth--;
        if (exception != null || !order.Capture ||
            (order.VoiceTypeId == null && !order.Gesture.HasValue))
            return;

        messageBroker.Publish(order.Issuer,
            new AgentOrderPresented(order.Issuer, order.VoiceTypeId, order.Gesture));
    }

    private sealed class OrderScope : IDisposable
    {
        internal OrderScope Previous { get; }
        internal Agent Issuer { get; }
        internal int Depth { get; }
        internal bool Capture { get; }
        internal OrderGestureData? Inputs { get; }
        internal bool Accepted { get; set; }
        internal string VoiceTypeId { get; set; }
        internal OrderGestureData? Gesture => Accepted ? Inputs : null;

        internal OrderScope(
            OrderScope previous,
            Agent issuer,
            OrderGestureData? inputs,
            int depth,
            bool capture)
        {
            Previous = previous;
            Issuer = issuer;
            Inputs = inputs;
            Depth = depth;
            Capture = capture;
        }

        public void Dispose()
        {
            OrderVoiceContext.current = Previous;
            OrderVoiceContext.contextDepth--;
        }
    }
}
