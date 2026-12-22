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
    void Apply(NetworkAgentVoicePlayed voice, Action<Agent, NetworkAgentVoicePlayed> playVoice);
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
    private readonly Dictionary<Guid, PendingOrderGesture> pending =
        new Dictionary<Guid, PendingOrderGesture>();

    public OrderGestureApplier(INetworkAgentRegistry agentRegistry, IVoiceClock clock)
    {
        this.agentRegistry = agentRegistry;
        this.clock = clock;
    }

    public void Apply(NetworkAgentVoicePlayed voice, Action<Agent, NetworkAgentVoicePlayed> playVoice)
    {
        var order = new PendingOrderGesture(voice, playVoice, clock.Milliseconds);
        pending[voice.AgentId] = order;
        if (agentRegistry.TryGetAgentInfo(voice.AgentId, out var issuer))
            TryApply(order, issuer);
    }

    public void RetryOrderGesture(CoopAgentInfo issuer)
    {
        if (pending.TryGetValue(issuer.AgentId, out var order))
            TryApply(order, issuer);
    }

    public void Poll()
    {
        if (pending.Count == 0) return;

        foreach (var id in new List<Guid>(pending.Keys))
        {
            agentRegistry.TryGetAgentInfo(id, out var issuer);
            if (pending.TryGetValue(id, out var order))
                TryApply(order, issuer);
        }
    }

    private void TryApply(PendingOrderGesture order, CoopAgentInfo issuer)
    {
        Guid id = order.Voice.AgentId;
        if (clock.Milliseconds - order.ReceivedAtMilliseconds > RetryWindowMilliseconds)
        {
            pending.Remove(id);
            if (order.IsBound)
                Logger.Debug("Order gesture pose retry expired for agent {AgentId} voice {VoiceTypeId}",
                    id, order.Voice.VoiceTypeId);
            else
                Logger.Warning("Failed to find agent {AgentId} for order voice {VoiceTypeId}",
                    id, order.Voice.VoiceTypeId);
            return;
        }

        Agent agent = issuer?.Agent;
        if (agent == null)
        {
            // A spawn can still arrive, but a bound order must never follow a replacement puppet.
            if (order.IsBound) pending.Remove(id);
            return;
        }

        if (order.IsBound && (order.Agent != agent || order.AuthorityRevision != issuer.AuthorityRevision))
        {
            pending.Remove(id);
            return;
        }

        if (agent.Mission != Mission.Current || !agent.IsActive() || agentRegistry.IsLocallyControlled(id))
        {
            pending.Remove(id);
            return;
        }

        bool firstDelivery = !order.IsBound;
        if (firstDelivery) order.Bind(issuer);

        OrderGestureData gesture = order.Voice.Gesture.Value;
        if (agent.HasMount == gesture.IsMounted
            && AgentEquipmentData.TryReadWieldedWeaponClass(agent, out var weapon)
            && weapon == gesture.WeaponClass)
        {
            pending.Remove(id);
            GameThread.RunSafe(() =>
            {
                using (new AllowedThread())
                    OrderGestureReplayPatch.Play(agent, gesture.Order, gesture.IsLeftStance);
            }, context: "play order gesture");
        }

        // The callout needs only the issuer. Only the pose waits for a mount or weapon update.
        if (firstDelivery) order.PlayVoice(agent, order.Voice);
    }

    public void Dispose() => pending.Clear();

    private sealed class PendingOrderGesture
    {
        public NetworkAgentVoicePlayed Voice { get; }
        public Action<Agent, NetworkAgentVoicePlayed> PlayVoice { get; }
        public long ReceivedAtMilliseconds { get; }
        public Agent Agent { get; private set; }
        public long AuthorityRevision { get; private set; }
        public bool IsBound => Agent != null;

        public PendingOrderGesture(NetworkAgentVoicePlayed voice, Action<Agent, NetworkAgentVoicePlayed> playVoice,
            long receivedAtMilliseconds)
        {
            Voice = voice;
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
