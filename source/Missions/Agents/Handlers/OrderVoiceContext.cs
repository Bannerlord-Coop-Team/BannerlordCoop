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
    void CompleteOrder(IDisposable scope, Exception exception);
}

/// <summary>Holds one vanilla order's voice and accepted gesture while its nested calls run.</summary>
public sealed class OrderVoiceContext : IOrderVoiceContext
{
    private int contextDepth;

    private OrderScope current;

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
        var scope = new OrderScope(this, previous, issuer, capture ? inputs : null, contextDepth, capture);
        current = capture ? scope : null;
        return scope;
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
        // Nested order calls get their own scope. Only MakeVoice at this exact depth belongs to this order.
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

    public void CompleteOrder(IDisposable scope, Exception exception)
    {
        if (!(scope is OrderScope order)) return;

        order.Dispose();
        if (exception != null || !order.Capture ||
            (order.VoiceTypeId == null && !order.Gesture.HasValue))
            return;

        messageBroker.Publish(order.Issuer,
            new AgentOrderPresented(order.Issuer, order.VoiceTypeId, order.Gesture));
    }

    private sealed class OrderScope : IDisposable
    {
        private readonly OrderVoiceContext context;
        private bool disposed;
        internal OrderScope Previous { get; }
        internal Agent Issuer { get; }
        internal int Depth { get; }
        internal bool Capture { get; }
        internal OrderGestureData? Inputs { get; }
        internal bool Accepted { get; set; }
        internal string VoiceTypeId { get; set; }
        internal OrderGestureData? Gesture => Accepted ? Inputs : null;

        internal OrderScope(
            OrderVoiceContext context,
            OrderScope previous,
            Agent issuer,
            OrderGestureData? inputs,
            int depth,
            bool capture)
        {
            this.context = context;
            Previous = previous;
            Issuer = issuer;
            Inputs = inputs;
            Depth = depth;
            Capture = capture;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            context.current = Previous;
            context.contextDepth--;
        }
    }
}
