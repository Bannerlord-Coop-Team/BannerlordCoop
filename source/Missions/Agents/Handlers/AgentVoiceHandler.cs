using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using Missions.Agents.Messages;
using Missions.Agents.Packets;
using Missions.Agents.Patches;
using Missions.Agents.Voice;
using Serilog;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

/// <summary>
/// Selects and replicates exact vanilla player battle-order recordings between mission clients.
/// </summary>
public interface IAgentVoiceHandler : IHandler
{
    void WarmUp();
    void PollVoices();
    void RetryOrderGesture(CoopAgentInfo issuer);
}

/// <inheritdoc cref="IAgentVoiceHandler"/>
public class AgentVoiceHandler : IAgentVoiceHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<AgentVoiceHandler>();
    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IVanillaOrderVoiceService voiceService;
    private readonly Queue<PendingLocalVoice> pendingLocalVoices = new Queue<PendingLocalVoice>();
    private readonly Dictionary<Guid, (Agent Agent, long Revision, long ReceivedAt, NetworkAgentVoicePlayed Voice)>
        pendingGestures = new();
    private bool disposed;

    public AgentVoiceHandler(
        INetworkAgentRegistry agentRegistry,
        IBattleNetwork network,
        IMessageBroker messageBroker,
        IVanillaOrderVoiceService voiceService)
    {
        this.agentRegistry = agentRegistry;
        this.network = network;
        this.messageBroker = messageBroker;
        this.voiceService = voiceService;

        messageBroker.Subscribe<AgentVoicePlayed>(HandleLocalVoice);
        messageBroker.Subscribe<NetworkAgentVoicePlayed>(HandleNetworkVoice);
    }

    private void HandleLocalVoice(MessagePayload<AgentVoicePlayed> payload)
    {
        AgentVoicePlayed voice = payload.What;
        if (Mission.Current == null || voice.Agent != Mission.Current.MainAgent) return;
        if (!agentRegistry.IsLocallyControlled(voice.Agent)) return;

        if (!agentRegistry.TryGetAgentInfo(voice.Agent, out var agentInfo))
        {
            Logger.Warning("Failed to find the local player agent for order voice {VoiceTypeId}", voice.VoiceTypeId);
            return;
        }

        if (voice.Order?.Completed != true && voiceService.TrySelectClip(
                voice.Agent.GetAgentVoiceDefinition(), voice.VoiceTypeId, out var clip))
        {
            voice.Handled = true;
            // Playback on the mission tick sees the gesture captured after the MakeVoice hook.
            pendingLocalVoices.Enqueue(new PendingLocalVoice(
                voice.Agent, agentInfo.AgentId, voice.VoiceTypeId, clip, voice.Order));
            return;
        }

        if (voice.Order == null || voice.Order.Completed)
            network.SendAll(new NetworkAgentVoicePlayed(agentInfo.AgentId, voice.VoiceTypeId, null, voice.Order?.Gesture));
    }

    private void HandleNetworkVoice(MessagePayload<NetworkAgentVoicePlayed> payload)
    {
        NetworkAgentVoicePlayed voice = payload.What;
        if (string.IsNullOrEmpty(voice.VoiceTypeId) && !voice.Gesture.HasValue) return;

        GameThread.RunSafe(() =>
        {
            if (disposed || Mission.Current == null) return;
            if (agentRegistry.IsLocallyControlled(voice.AgentId)) return;

            if (voice.Gesture.HasValue)
            {
                // The spawn can be waiting for a team or a free slot when the order arrives.
                pendingGestures[voice.AgentId] = (null, 0, Stopwatch.GetTimestamp(), voice);
                if (agentRegistry.TryGetAgentInfo(voice.AgentId, out var issuer)) RetryOrderGesture(issuer);
                return;
            }

            if (!agentRegistry.TryGetAgentInfo(voice.AgentId, out var agentInfo))
            {
                Logger.Warning("Failed to find agent {AgentId} for order voice {VoiceTypeId}",
                    voice.AgentId, voice.VoiceTypeId);
                return;
            }

            Agent agent = agentInfo.Agent;
            if (agent == null || agent.Mission != Mission.Current || !agent.IsActive()) return;
            PlayNetworkVoice(agent, voice);
        });
    }

    private void PlayNetworkVoice(Agent agent, NetworkAgentVoicePlayed voice)
    {
        if (string.IsNullOrEmpty(voice.VoiceTypeId)) return;
        GameThread.RunSafe(() =>
        {
            if (!string.IsNullOrEmpty(voice.SampleName) &&
                voiceService.TryGetClip(
                    voice.SampleName,
                    voice.VoiceTypeId,
                    agent.GetAgentVoiceDefinition(),
                    out var clip) &&
                voiceService.TryPlay(agent, clip))
            {
                Logger.Debug("Playing network order voice sample {SampleName} for agent {AgentId}",
                    voice.SampleName, voice.AgentId);
                return;
            }

            if (!string.IsNullOrEmpty(voice.SampleName))
            {
                Logger.Warning("Failed to play exact order voice sample {SampleName} for agent {AgentId}; using vanilla voice {VoiceTypeId}",
                    voice.SampleName, voice.AgentId, voice.VoiceTypeId);
            }

            using (new AllowedThread())
            {
                agent.MakeVoice(
                    new SkinVoiceManager.SkinVoiceType(voice.VoiceTypeId),
                    SkinVoiceManager.CombatVoiceNetworkPredictionType.NoPrediction);
            }
        });
    }

    public void RetryOrderGesture(CoopAgentInfo issuer)
    {
        Guid id = issuer.AgentId;
        if (!pendingGestures.TryGetValue(id, out var pending)) return;

        Agent agent = issuer.Agent;
        bool firstDelivery = pending.Agent == null;
        if (agent == null || agent.Mission != Mission.Current
            || (!firstDelivery && (pending.Agent != agent || issuer.AuthorityRevision != pending.Revision))
            || !agent.IsActive() || agentRegistry.IsLocallyControlled(id)
            || OrderExpired(pending.ReceivedAt))
        {
            pendingGestures.Remove(id);
            return;
        }

        OrderGestureData gesture = pending.Voice.Gesture.Value;
        if (agent.HasMount == gesture.IsMounted && AgentEquipmentData.TryReadWieldedWeaponClass(agent, out var weapon)
            && weapon == gesture.WeaponClass)
        {
            pendingGestures.Remove(id);
            GameThread.RunSafe(() =>
            {
                using (new AllowedThread())
                    OrderGestureReplayPatch.Play(agent, gesture.Order, gesture.IsLeftStance);
            }, context: "play order gesture");
        }
        else if (firstDelivery)
        {
            // Only the pose may retry, and only on this incarnation of the issuer.
            pendingGestures[id] = (agent, issuer.AuthorityRevision, pending.ReceivedAt, pending.Voice);
        }

        if (firstDelivery) PlayNetworkVoice(agent, pending.Voice);
    }

    private static bool OrderExpired(long receivedAt) => Stopwatch.GetTimestamp() - receivedAt > Stopwatch.Frequency / 2;

    public void PollVoices()
    {
        voiceService.Tick();
        if (pendingGestures.Count > 0)
        {
            foreach (var id in new List<Guid>(pendingGestures.Keys))
            {
                if (agentRegistry.TryGetAgentInfo(id, out var issuer))
                    RetryOrderGesture(issuer);
                else if (pendingGestures.TryGetValue(id, out var pending)
                    && (pending.Agent != null || OrderExpired(pending.ReceivedAt)))
                    pendingGestures.Remove(id);
            }
        }

        while (pendingLocalVoices.Count > 0)
        {
            PendingLocalVoice pending = pendingLocalVoices.Dequeue();
            Agent agent = pending.Agent;
            if (Mission.Current == null || agent == null || agent.Mission != Mission.Current || !agent.IsActive())
                continue;

            string sampleName = null;
            if (voiceService.TryPlay(agent, pending.Clip))
            {
                sampleName = pending.Clip.SampleName;
                Logger.Debug("Playing local order voice sample {SampleName} for {VoiceTypeId}",
                    sampleName, pending.VoiceTypeId);
            }
            else
            {
                using (new AllowedThread())
                {
                    agent.MakeVoice(
                        new SkinVoiceManager.SkinVoiceType(pending.VoiceTypeId),
                        SkinVoiceManager.CombatVoiceNetworkPredictionType.NoPrediction);
                }
            }

            network.SendAll(new NetworkAgentVoicePlayed(
                pending.AgentId,
                pending.VoiceTypeId,
                sampleName,
                pending.Order?.Gesture));
        }
    }

    public void WarmUp()
    {
        voiceService.WarmUp();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        pendingLocalVoices.Clear();
        pendingGestures.Clear();
        messageBroker.Unsubscribe<AgentVoicePlayed>(HandleLocalVoice);
        messageBroker.Unsubscribe<NetworkAgentVoicePlayed>(HandleNetworkVoice);
        voiceService.Dispose();
    }

    private sealed class PendingLocalVoice
    {
        public Agent Agent { get; }
        public Guid AgentId { get; }
        public string VoiceTypeId { get; }
        public VanillaOrderVoiceClip Clip { get; }
        public OrderVoiceContextPatch.OrderScope Order { get; }

        public PendingLocalVoice(
            Agent agent,
            Guid agentId,
            string voiceTypeId,
            VanillaOrderVoiceClip clip,
            OrderVoiceContextPatch.OrderScope order)
        {
            Agent = agent;
            AgentId = agentId;
            VoiceTypeId = voiceTypeId;
            Clip = clip;
            Order = order;
        }
    }
}
