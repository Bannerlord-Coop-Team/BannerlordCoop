#if DEBUG
using Common.Serialization;
using Missions.Agents.Packets;
using Newtonsoft.Json;
using ProtoBuf;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using TaleWorlds.MountAndBlade;

namespace Missions.Diagnostics;

/// <summary>Records a bounded, post-native animation trace for explicitly selected battle agents.</summary>
internal sealed class MissionAnimationEvidence
{
    private const int MaximumSamples = 24000;
    internal const int MaximumAgents = 8;

    private readonly Mission mission;
    private readonly string path;
    private readonly HashSet<Guid> agentIds;
    private readonly DateTime startUtc = DateTime.UtcNow;
    private readonly long startedAt = Stopwatch.GetTimestamp();
    private readonly List<object> samples = new List<object>();
    private readonly List<object> reactions = new List<object>();
    private readonly int[] locomotionChannelCounts = new int[2];
    private readonly long[] locomotionChannelBytes = new long[2];

    private int sentActionPackets;
    private long sentActionPacketBytes;
    private bool truncated;
    private string packetReadError;

    public MissionAnimationEvidence(Mission mission, string path, Guid[] agentIds)
    {
        this.mission = mission;
        this.path = path;
        this.agentIds = new HashSet<Guid>(agentIds);
    }

    public void Sample(INetworkAgentRegistry registry)
    {
        if (mission != Mission.Current) return;

        double milliseconds = ElapsedMilliseconds();
        foreach (Guid id in agentIds)
        {
            if (!registry.TryGetAgentInfo(id, out var info)
                || info.Agent == null || info.Agent.Mission != mission || !info.Agent.IsActive())
                continue;
            if (samples.Count == MaximumSamples)
            {
                truncated = true;
                return;
            }

            Agent agent = info.Agent;
            var position = agent.Position;
            var velocity = agent.GetRealGlobalVelocity();
            samples.Add(new
            {
                milliseconds,
                agentId = id,
                agent.Name,
                owned = registry.IsLocallyControlled(id),
                controller = agent.Controller.ToString(),
                mounted = agent.HasMount,
                crouched = agent.CrouchMode,
                walking = agent.WalkMode,
                health = agent.Health,
                position = new[] { position.x, position.y, position.z },
                speed = velocity.AsVec2.Length,
                channel0 = ReadChannel(agent, 0),
                channel1 = ReadChannel(agent, 1),
            });
        }
    }

    public void RecordReaction(
        INetworkAgentRegistry registry, Agent affected, Agent affector, string kind, int damage)
    {
        if (Mission.Current != mission) return;

        Guid affectedId = Guid.Empty;
        Guid affectorId = Guid.Empty;
        bool affectedKnown = affected != null && registry.TryGetCosmeticAgentId(affected, out affectedId);
        bool affectorKnown = affector != null && registry.TryGetCosmeticAgentId(affector, out affectorId);
        if ((!affectedKnown || !agentIds.Contains(affectedId))
            && (!affectorKnown || !agentIds.Contains(affectorId)))
            return;
        if (reactions.Count == MaximumSamples)
        {
            truncated = true;
            return;
        }

        reactions.Add(new
        {
            milliseconds = ElapsedMilliseconds(),
            kind,
            victim = affectedKnown ? affectedId : (Guid?)null,
            attacker = affectorKnown ? affectorId : (Guid?)null,
            damage,
            channel0 = affectedKnown ? ReadChannel(affected, 0) : null,
            channel1 = affectedKnown ? ReadChannel(affected, 1) : null,
        });
    }

    public void RecordSent(AgentActionPacket packet, byte[] wrapped)
    {
        if (Mission.Current != mission) return;

        sentActionPackets++;
        sentActionPacketBytes += wrapped.Length;
        if (packetReadError != null) return;

        try
        {
            CountLocomotionBytes(packet, wrapped);
        }
        catch (Exception exception)
        {
            packetReadError = exception.Message;
        }
    }

    private void CountLocomotionBytes(AgentActionPacket packet, byte[] wrapped)
    {
        ProtoBufSerializer.ReadWrapper(wrapped, out _, out int offset, out int length);
        var reader = ProtoReader.State.Create(new ReadOnlyMemory<byte>(wrapped, offset, length), null, null);
        try
        {
            int row = 0;
            int field;
            while ((field = reader.ReadFieldHeader()) != 0)
            {
                if (field != 2)
                {
                    reader.SkipField();
                    continue;
                }

                AgentActionData action = packet.Actions[row++];
                var item = reader.StartSubItem();
                int channel0Bytes = 0;
                int channel1Bytes = 0;
                while (true)
                {
                    long start = reader.GetPosition();
                    field = reader.ReadFieldHeader();
                    if (field == 0) break;
                    reader.SkipField();
                    int bytes = (int)(reader.GetPosition() - start);
                    if (field == 1 || field == 2 || field == 3 || field == 13)
                        channel0Bytes += bytes;
                    else if (field == 4 || field == 5 || field == 6 || field == 14)
                        channel1Bytes += bytes;
                }
                reader.EndSubItem(item);

                if (action.IsMounted) continue;
                CountLocomotionChannel(0, action.Action0Index, channel0Bytes);
                CountLocomotionChannel(1, action.Action1Index, channel1Bytes);
            }
            if (row != packet.Actions.Length)
                throw new InvalidDataException("Serialized action count differed from the packet.");
        }
        finally
        {
            reader.Dispose();
        }
    }

    internal static bool IsLocomotionName(string name) =>
        name == "act_idle"
        || name?.StartsWith("act_walk_", StringComparison.Ordinal) == true
        || name?.StartsWith("act_run_", StringComparison.Ordinal) == true
        || name?.StartsWith("act_crouch_walk_", StringComparison.Ordinal) == true
        || name?.StartsWith("act_crouch_run_", StringComparison.Ordinal) == true
        || name?.StartsWith("act_crouch_turn_", StringComparison.Ordinal) == true
        || (name?.StartsWith("act_idle_", StringComparison.Ordinal) == true
            && name != "act_idle_to_bar"
            && name != "act_idle_from_bar");

    private void CountLocomotionChannel(int channel, int action, int bytes)
    {
        if (bytes == 0 || action < 0 || !IsLocomotionName(AgentActionData.GetActionNameWithCode(action)))
            return;

        locomotionChannelCounts[channel]++;
        locomotionChannelBytes[channel] += bytes;
    }

    private static object ReadChannel(Agent agent, int channel)
    {
        int index = agent.GetCurrentAction(channel).Index;
        return new
        {
            index,
            name = index < 0 ? "act_none" : AgentActionData.GetActionNameWithCode(index),
            type = agent.GetCurrentActionType(channel).ToString(),
            progress = agent.GetCurrentActionProgress(channel),
        };
    }

    private double ElapsedMilliseconds() =>
        1000d * (Stopwatch.GetTimestamp() - startedAt) / Stopwatch.Frequency;

    public string Write()
    {
        var document = new
        {
            schema = "coop-battle-animation/1",
            startUtc,
            durationMilliseconds = ElapsedMilliseconds(),
            agentIds,
            truncated,
            samples,
            reactions,
            sentActionPackets,
            sentActionPacketBytes,
            packetReadError,
            locomotionChannelCounts,
            locomotionChannelBytes,
        };
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(file))
            JsonSerializer.CreateDefault().Serialize(writer, document);

        return path;
    }
}
#endif
