using Common;
using Common.Logging;
using Common.Util;
using Common.Voice;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

public interface IOrderGestureApplier : IDisposable
{
    void Apply(Guid agentId, OrderGestureData? gesture, string voiceTypeId, Action<Agent> playVoice);
    void RetryOrderGesture(CoopAgentInfo issuer);
    void Poll();
}

/// <summary>Applies replicated order gestures after the remote issuer has the matching pose and equipment.</summary>
public sealed class OrderGestureApplier : IOrderGestureApplier
{
    private const long RetryWindowMilliseconds = 500;
    private static readonly ILogger Logger = LogManager.GetLogger<OrderGestureApplier>();

    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IVoiceClock clock;
    private readonly Dictionary<Guid, PendingOrderGesture> pendingGestures =
        new Dictionary<Guid, PendingOrderGesture>();
    private readonly Dictionary<Guid, PendingOrderVoice> pendingVoices =
        new Dictionary<Guid, PendingOrderVoice>();

    public OrderGestureApplier(INetworkAgentRegistry agentRegistry, IVoiceClock clock)
    {
        this.agentRegistry = agentRegistry;
        this.clock = clock;
    }

    public void Apply(Guid agentId, OrderGestureData? gesture, string voiceTypeId, Action<Agent> playVoice)
    {
        if (gesture.HasValue)
        {
            var order = new PendingOrderGesture(
                agentId, gesture.Value, voiceTypeId, playVoice, clock.Milliseconds);
            pendingGestures[agentId] = order;
            if (agentRegistry.TryGetAgentInfo(agentId, out var issuer))
                TryApply(order, issuer);
            return;
        }

        var voice = new PendingOrderVoice(agentId, voiceTypeId, playVoice, clock.Milliseconds);
        if (agentRegistry.TryGetAgentInfo(agentId, out var voiceIssuer))
        {
            TryApplyVoice(voice, voiceIssuer);
            return;
        }

        // A voice-only callout must not replace a gesture waiting for the same issuer.
        pendingVoices[agentId] = voice;
    }

    public void RetryOrderGesture(CoopAgentInfo issuer)
    {
        if (pendingGestures.TryGetValue(issuer.AgentId, out var order))
            TryApply(order, issuer);
    }

    public void Poll()
    {
        if (pendingGestures.Count > 0)
        {
            foreach (var order in new List<PendingOrderGesture>(pendingGestures.Values))
            {
                agentRegistry.TryGetAgentInfo(order.AgentId, out var issuer);
                // A null issuer still reaches TryApply so an unresolved order can expire and be logged.
                TryApply(order, issuer);
            }
        }

        if (pendingVoices.Count > 0)
        {
            foreach (var voice in new List<PendingOrderVoice>(pendingVoices.Values))
            {
                agentRegistry.TryGetAgentInfo(voice.AgentId, out var issuer);
                TryApplyVoice(voice, issuer);
            }
        }
    }

    private void TryApply(PendingOrderGesture order, CoopAgentInfo issuer)
    {
        Guid id = order.AgentId;
        if (clock.Milliseconds - order.ReceivedAtMilliseconds > RetryWindowMilliseconds)
        {
            pendingGestures.Remove(id);
            if (order.IsBound)
                Logger.Debug("Order gesture pose retry expired for agent {AgentId} voice {VoiceTypeId}",
                    id, order.VoiceTypeId);
            else
                Logger.Warning("Failed to find agent {AgentId} for order voice {VoiceTypeId}",
                    id, order.VoiceTypeId);
            return;
        }

        Agent agent = issuer?.Agent;
        if (agent == null)
        {
            // A spawn can still arrive, but a bound order must never follow a replacement puppet.
            if (order.IsBound) pendingGestures.Remove(id);
            return;
        }

        if (order.IsBound && (order.Agent != agent || order.AuthorityRevision != issuer.AuthorityRevision))
        {
            pendingGestures.Remove(id);
            return;
        }

        if (agent.Mission != Mission.Current || !agent.IsActive() || agentRegistry.IsLocallyControlled(id))
        {
            pendingGestures.Remove(id);
            return;
        }

        bool firstDelivery = !order.IsBound;
        if (firstDelivery) order.Bind(issuer);

        bool playPose = agent.HasMount == order.Gesture.IsMounted
            && AgentEquipmentData.TryReadWieldedWeaponClass(agent, out var weapon)
            && weapon == order.Gesture.WeaponClass;
        if (playPose) pendingGestures.Remove(id);
        if (!playPose && !firstDelivery) return;

        GameThread.RunSafe(() =>
        {
            if (playPose)
            {
                using (new AllowedThread())
                    OrderGestureReplayPatch.Play(agent, order.Gesture.Order, order.Gesture.IsLeftStance);
            }

            if (firstDelivery) order.PlayVoice(agent);
        }, context: "apply order presentation");
    }

    private void TryApplyVoice(PendingOrderVoice voice, CoopAgentInfo issuer)
    {
        if (clock.Milliseconds - voice.ReceivedAtMilliseconds > RetryWindowMilliseconds)
        {
            pendingVoices.Remove(voice.AgentId);
            Logger.Warning("Failed to find agent {AgentId} for order voice {VoiceTypeId}",
                voice.AgentId, voice.VoiceTypeId);
            return;
        }

        Agent agent = issuer?.Agent;
        if (agent == null) return;

        pendingVoices.Remove(voice.AgentId);
        if (agent.Mission != Mission.Current || !agent.IsActive() || agentRegistry.IsLocallyControlled(voice.AgentId))
            return;

        GameThread.RunSafe(() => voice.PlayVoice(agent), context: "apply order presentation");
    }

    public void Dispose()
    {
        pendingGestures.Clear();
        pendingVoices.Clear();
    }

    private sealed class PendingOrderGesture
    {
        public Guid AgentId { get; }
        public OrderGestureData Gesture { get; }
        public string VoiceTypeId { get; }
        public Action<Agent> PlayVoice { get; }
        public long ReceivedAtMilliseconds { get; }
        public Agent Agent { get; private set; }
        public long AuthorityRevision { get; private set; }
        public bool IsBound => Agent != null;

        public PendingOrderGesture(
            Guid agentId,
            OrderGestureData gesture,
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

    private sealed class PendingOrderVoice
    {
        public Guid AgentId { get; }
        public string VoiceTypeId { get; }
        public Action<Agent> PlayVoice { get; }
        public long ReceivedAtMilliseconds { get; }

        public PendingOrderVoice(
            Guid agentId,
            string voiceTypeId,
            Action<Agent> playVoice,
            long receivedAtMilliseconds)
        {
            AgentId = agentId;
            VoiceTypeId = voiceTypeId;
            PlayVoice = playVoice;
            ReceivedAtMilliseconds = receivedAtMilliseconds;
        }
    }
}
