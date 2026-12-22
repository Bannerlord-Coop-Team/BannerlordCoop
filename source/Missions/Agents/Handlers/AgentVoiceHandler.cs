using Common;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using Missions.Agents.Messages;
using Missions.Agents.Voice;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.MountAndBlade;

namespace Missions.Agents.Handlers;

/// <summary>
/// Selects and replicates exact vanilla player battle-order recordings between mission clients.
/// </summary>
public interface IAgentVoiceHandler : IHandler
{
    void WarmUp();
    void PollVoices();
}

/// <inheritdoc cref="IAgentVoiceHandler"/>
public class AgentVoiceHandler : IAgentVoiceHandler
{
    private static readonly ILogger Logger = LogManager.GetLogger<AgentVoiceHandler>();
    private readonly INetworkAgentRegistry agentRegistry;
    private readonly IBattleNetwork network;
    private readonly IMessageBroker messageBroker;
    private readonly IVanillaOrderVoiceService voiceService;
    private readonly IOrderGestureApplier orderGestureApplier;
    private readonly Queue<PendingLocalVoice> pendingLocalVoices = new Queue<PendingLocalVoice>();
    private bool disposed;

    public AgentVoiceHandler(
        INetworkAgentRegistry agentRegistry,
        IBattleNetwork network,
        IMessageBroker messageBroker,
        IVanillaOrderVoiceService voiceService,
        IOrderGestureApplier orderGestureApplier)
    {
        this.agentRegistry = agentRegistry;
        this.network = network;
        this.messageBroker = messageBroker;
        this.voiceService = voiceService;
        this.orderGestureApplier = orderGestureApplier;

        messageBroker.Subscribe<AgentVoicePlayed>(HandleLocalVoice);
        messageBroker.Subscribe<AgentOrderPresented>(HandleLocalOrder);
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

        if (!string.IsNullOrEmpty(voice.VoiceTypeId) && voiceService.TrySelectClip(
                voice.Agent.GetAgentVoiceDefinition(), voice.VoiceTypeId, out var clip))
        {
            voice.Handled = true;
            pendingLocalVoices.Enqueue(new PendingLocalVoice(
                voice.Agent, agentInfo.AgentId, voice.VoiceTypeId, clip, null));
            return;
        }

        // Without an exact clip, formation callouts still have their original MakeVoice call.
        var presentation = new PendingLocalVoice(voice.Agent, agentInfo.AgentId, voice.VoiceTypeId, null, null);
        PlayAndSendLocalVoice(presentation, playFallback: false);
    }

    private void HandleLocalOrder(MessagePayload<AgentOrderPresented> payload)
    {
        AgentOrderPresented order = payload.What;
        if (Mission.Current == null || order.Agent != Mission.Current.MainAgent) return;
        if (!agentRegistry.IsLocallyControlled(order.Agent)) return;

        if (!agentRegistry.TryGetAgentInfo(order.Agent, out var agentInfo))
        {
            Logger.Warning("Failed to find the local player agent for order voice {VoiceTypeId}", order.VoiceTypeId);
            return;
        }

        if (!string.IsNullOrEmpty(order.VoiceTypeId) && voiceService.TrySelectClip(
                order.Agent.GetAgentVoiceDefinition(), order.VoiceTypeId, out var clip))
        {
            pendingLocalVoices.Enqueue(new PendingLocalVoice(
                order.Agent, agentInfo.AgentId, order.VoiceTypeId, clip, order.Gesture));
            return;
        }

        var presentation = new PendingLocalVoice(
            order.Agent, agentInfo.AgentId, order.VoiceTypeId, null, order.Gesture);
        PlayAndSendLocalVoice(presentation, playFallback: true);
    }

    private void HandleNetworkVoice(MessagePayload<NetworkAgentVoicePlayed> payload)
    {
        NetworkAgentVoicePlayed voice = payload.What;
        if (string.IsNullOrEmpty(voice.VoiceTypeId) && !voice.Gesture.HasValue) return;

        GameThread.RunSafe(() =>
        {
            if (disposed || Mission.Current == null) return;
            if (agentRegistry.IsLocallyControlled(voice.AgentId)) return;

            // The spawn can be waiting for a team or a free slot when the order arrives.
            orderGestureApplier.Apply(
                voice.AgentId,
                voice.Gesture,
                voice.VoiceTypeId,
                agent => PlayNetworkVoice(agent, voice));
        });
    }

    private void PlayNetworkVoice(Agent agent, NetworkAgentVoicePlayed voice)
    {
        if (string.IsNullOrEmpty(voice.VoiceTypeId)) return;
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

        PlayVanillaVoice(agent, voice.VoiceTypeId);
    }

    private static void PlayVanillaVoice(Agent agent, string voiceTypeId)
    {
        using (new AllowedThread())
        {
            agent.MakeVoice(
                new SkinVoiceManager.SkinVoiceType(voiceTypeId),
                SkinVoiceManager.CombatVoiceNetworkPredictionType.NoPrediction);
        }
    }

    public void PollVoices()
    {
        voiceService.Tick();
        orderGestureApplier.Poll();

        while (pendingLocalVoices.Count > 0)
        {
            PendingLocalVoice pending = pendingLocalVoices.Dequeue();
            Agent agent = pending.Agent;
            if (Mission.Current == null || agent == null || agent.Mission != Mission.Current || !agent.IsActive())
                continue;

            PlayAndSendLocalVoice(pending, playFallback: true);
        }
    }

    private void PlayAndSendLocalVoice(PendingLocalVoice voice, bool playFallback)
    {
        string sampleName = null;
        if (voice.Clip != null && voiceService.TryPlay(voice.Agent, voice.Clip))
        {
            sampleName = voice.Clip.SampleName;
            Logger.Debug("Playing local order voice sample {SampleName} for {VoiceTypeId}",
                sampleName, voice.VoiceTypeId);
        }
        else if (playFallback && !string.IsNullOrEmpty(voice.VoiceTypeId))
        {
            PlayVanillaVoice(voice.Agent, voice.VoiceTypeId);
        }

        network.SendAll(new NetworkAgentVoicePlayed(voice.AgentId, voice.VoiceTypeId, sampleName, voice.Gesture));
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
        messageBroker.Unsubscribe<AgentVoicePlayed>(HandleLocalVoice);
        messageBroker.Unsubscribe<AgentOrderPresented>(HandleLocalOrder);
        messageBroker.Unsubscribe<NetworkAgentVoicePlayed>(HandleNetworkVoice);
        voiceService.Dispose();
    }

    private sealed class PendingLocalVoice
    {
        public Agent Agent { get; }
        public Guid AgentId { get; }
        public string VoiceTypeId { get; }
        public VanillaOrderVoiceClip Clip { get; }
        public OrderGestureData? Gesture { get; }

        public PendingLocalVoice(
            Agent agent,
            Guid agentId,
            string voiceTypeId,
            VanillaOrderVoiceClip clip,
            OrderGestureData? gesture)
        {
            Agent = agent;
            AgentId = agentId;
            VoiceTypeId = voiceTypeId;
            Clip = clip;
            Gesture = gesture;
        }
    }
}
