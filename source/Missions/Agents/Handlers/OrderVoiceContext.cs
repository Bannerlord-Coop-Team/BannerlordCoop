using Coop.Api.Messaging;
using Missions.Agents.Messages;
using System;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IOrderScope : IDisposable
{
    void Complete(Exception exception);
}

public interface IOrderVoiceContext
{
    bool IsActive { get; }
    IOrderScope BeginOrder(Agent issuer, OrderGestureData? inputs);
    IOrderScope BeginUncapturedScope();
    bool TryCaptureVoice(Agent issuer, string voiceTypeId);
    void RecordAcceptance(bool accepted);
}

/// <summary>Holds one vanilla order's voice and accepted gesture while its nested calls run.</summary>
public sealed class OrderVoiceContext : IOrderVoiceContext
{
    private readonly IMessageBroker messageBroker;
    private int contextDepth;
    private OrderScope current;

    public OrderVoiceContext(IMessageBroker messageBroker)
    {
        this.messageBroker = messageBroker;
    }

    public bool IsActive => contextDepth > 0;

    public IOrderScope BeginOrder(Agent issuer, OrderGestureData? inputs)
    {
        var scope = new OrderScope(this, issuer, inputs);
        current = scope;
        return scope;
    }

    public IOrderScope BeginUncapturedScope()
    {
        var scope = new OrderScope(this, null, null);
        // Keep formation callouts active without capturing them for an outer order.
        current = null;
        return scope;
    }

    public bool TryCaptureVoice(Agent issuer, string voiceTypeId)
    {
        if (current == null || current.Issuer != issuer) return false;

        current.VoiceTypeId = voiceTypeId;
        return true;
    }

    public void RecordAcceptance(bool accepted)
    {
        if (accepted && current != null)
            current.Accepted = true;
    }

    private sealed class OrderScope : IOrderScope
    {
        private readonly OrderVoiceContext context;
        private readonly OrderScope previous;
        private readonly OrderGestureData? inputs;
        private bool disposed;
        internal Agent Issuer { get; }
        internal bool Accepted { get; set; }
        internal string VoiceTypeId { get; set; }

        internal OrderScope(OrderVoiceContext context, Agent issuer, OrderGestureData? inputs)
        {
            this.context = context;
            previous = context.current;
            context.contextDepth++;
            Issuer = issuer;
            this.inputs = inputs;
        }

        public void Complete(Exception exception)
        {
            if (disposed) return;
            Dispose();
            var gesture = Accepted ? inputs : null;
            if (exception != null || (VoiceTypeId == null && !gesture.HasValue)) return;

            context.messageBroker.Publish(Issuer, new AgentOrderPresented(Issuer, VoiceTypeId, gesture));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            context.current = previous;
            context.contextDepth--;
        }
    }
}
