using Common;
using Common.Logging;
using Common.Util;
using Common.Voice;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IOrderPresentationApplier : IDisposable
{
    void Apply(Guid agentId, OrderGestureData? gesture, string voiceTypeId, Action<Agent> playVoice);
    void RetryOrderPresentation(CoopAgentInfo issuer);
    void Poll();
}

/// <summary>Presents a replicated battle order's voice and optional gesture once the remote issuer can play it.</summary>
public sealed class OrderPresentationApplier : IOrderPresentationApplier
{
    private const long RetryWindowMilliseconds = 500;
    private static readonly ILogger Logger = LogManager.GetLogger<OrderPresentationApplier>();

    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IVoiceClock clock;
    private readonly IAgentVisualActionAccessor visualActionAccessor;
    private readonly Dictionary<Guid, List<PendingOrderPresentation>> pendingPresentations =
        new Dictionary<Guid, List<PendingOrderPresentation>>();

    public OrderPresentationApplier(
        INetworkAgentRegistry agentRegistry,
        IVoiceClock clock,
        IAgentVisualActionAccessor visualActionAccessor)
    {
        this.agentRegistry = agentRegistry;
        this.clock = clock;
        this.visualActionAccessor = visualActionAccessor;
    }

    public void Apply(Guid agentId, OrderGestureData? gesture, string voiceTypeId, Action<Agent> playVoice)
    {
        var presentation = new PendingOrderPresentation(
            agentId, gesture, voiceTypeId, playVoice, clock.Milliseconds);
        if (!pendingPresentations.TryGetValue(agentId, out var entries))
        {
            entries = new List<PendingOrderPresentation>();
            pendingPresentations.Add(agentId, entries);
        }

        entries.Add(presentation);
        if (agentRegistry.TryGetAgentInfo(agentId, out var issuer))
            TryApply(presentation, issuer);
    }

    public void RetryOrderPresentation(CoopAgentInfo issuer)
    {
        if (!pendingPresentations.TryGetValue(issuer.AgentId, out var entries)) return;

        foreach (var presentation in new List<PendingOrderPresentation>(entries))
            TryApply(presentation, issuer);
    }

    public void Poll()
    {
        foreach (var pair in new List<KeyValuePair<Guid, List<PendingOrderPresentation>>>(pendingPresentations))
        {
            agentRegistry.TryGetAgentInfo(pair.Key, out var issuer);
            foreach (var presentation in new List<PendingOrderPresentation>(pair.Value))
            {
                // A null issuer still reaches TryApply so an unresolved presentation can expire and be logged.
                TryApply(presentation, issuer);
            }
        }
    }

    private void TryApply(PendingOrderPresentation presentation, CoopAgentInfo issuer)
    {
        if (!TryResolveIssuer(presentation, issuer, out var agent)) return;

        bool firstDelivery = !presentation.IsBound;
        if (firstDelivery) presentation.Bind(issuer);

        OrderGestureData? gesture = presentation.Gesture;
        bool playPose = gesture.HasValue
            && agent.HasMount == gesture.Value.IsMounted
            && AgentEquipmentData.TryReadWieldedWeaponClass(agent, out var weapon)
            && weapon == gesture.Value.WeaponClass;
        // The voice plays on first delivery. The pose waits until the mount and weapon match.
        if (playPose || !gesture.HasValue)
            Remove(presentation);
        else if (!firstDelivery)
            return;

        GameThread.RunSafe(() =>
        {
            if (firstDelivery)
                presentation.PlayVoice(agent);

            if (playPose)
                visualActionAccessor.PlayOrderGesture(agent, gesture.Value.Order,
                    gesture.Value.IsLeftStance);
        }, context: "apply order presentation");
    }

    private bool TryResolveIssuer(
        PendingOrderPresentation presentation,
        CoopAgentInfo issuer,
        out Agent agent)
    {
        Guid id = presentation.AgentId;
        if (clock.Milliseconds - presentation.ReceivedAtMilliseconds > RetryWindowMilliseconds)
        {
            Remove(presentation);
            if (presentation.IsBound)
                Logger.Debug("Order gesture pose retry expired for agent {AgentId} voice {VoiceTypeId}",
                    id, presentation.VoiceTypeId);
            else
                Logger.Warning("Failed to find agent {AgentId} for order voice {VoiceTypeId}",
                    id, presentation.VoiceTypeId);
            agent = null;
            return false;
        }

        agent = issuer?.Agent;
        if (agent == null)
        {
            // A spawn can still arrive, but a bound order must never follow a replacement puppet.
            if (presentation.IsBound) Remove(presentation);
            return false;
        }

        if (presentation.IsBound &&
            (presentation.Agent != agent || presentation.AuthorityRevision != issuer.AuthorityRevision))
        {
            Remove(presentation);
            return false;
        }

        if (agent.Mission != Mission.Current || !agent.IsActive() || agentRegistry.IsLocallyControlled(id))
        {
            Remove(presentation);
            return false;
        }
        return true;
    }

    private void Remove(PendingOrderPresentation presentation)
    {
        if (!pendingPresentations.TryGetValue(presentation.AgentId, out var entries)) return;
        entries.Remove(presentation);
        if (entries.Count == 0) pendingPresentations.Remove(presentation.AgentId);
    }

    public void Dispose()
    {
        pendingPresentations.Clear();
    }

    private sealed class PendingOrderPresentation
    {
        public Guid AgentId { get; }
        public OrderGestureData? Gesture { get; }
        public string VoiceTypeId { get; }
        public Action<Agent> PlayVoice { get; }
        public long ReceivedAtMilliseconds { get; }
        public Agent Agent { get; private set; }
        public long AuthorityRevision { get; private set; }
        public bool IsBound => Agent != null;

        public PendingOrderPresentation(
            Guid agentId,
            OrderGestureData? gesture,
            string voiceTypeId,
            Action<Agent> playVoice,
            long receivedAtMilliseconds)
        {
            AgentId = agentId;
            Gesture = gesture;
            VoiceTypeId = voiceTypeId;
            PlayVoice = playVoice;
            ReceivedAtMilliseconds = receivedAtMilliseconds;
        }

        public void Bind(CoopAgentInfo issuer)
        {
            Agent = issuer.Agent;
            AuthorityRevision = issuer.AuthorityRevision;
        }
    }

}
