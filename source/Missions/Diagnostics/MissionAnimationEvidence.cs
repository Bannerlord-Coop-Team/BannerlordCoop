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
using Path = System.IO.Path;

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
    private readonly List<object> sentActions = new List<object>();
    private readonly int[] locomotionChannelCounts = new int[2];
    private readonly long[] locomotionChannelBytes = new long[2];

    private int sentActionPackets;
    private long sentActionPacketBytes;
    private bool truncated;
    private string packetReadError;
    private double? durationMilliseconds;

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
                name = agent.Name,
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
            RecordSerializedActions(packet, wrapped);
        }
        catch (Exception exception)
        {
            packetReadError = exception.Message;
        }
    }

    private void RecordSerializedActions(AgentActionPacket packet, byte[] wrapped)
    {
        double milliseconds = ElapsedMilliseconds();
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

                int actionRow = row++;
                AgentActionData action = packet.Actions[actionRow];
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

                Guid id = packet.AgentIds[actionRow];
                bool selected = agentIds.Contains(id);
                if (!selected && action.IsMounted) continue;

                string name0 = ReadActionName(action.Action0Index);
                string name1 = ReadActionName(action.Action1Index);
                if (!action.IsMounted)
                {
                    CountLocomotionChannel(0, name0, channel0Bytes);
                    CountLocomotionChannel(1, name1, channel1Bytes);
                }
                if (!selected) continue;
                if (sentActions.Count == MaximumSamples)
                {
                    truncated = true;
                    continue;
                }
                sentActions.Add(new
                {
                    milliseconds,
                    agentId = id,
                    controllerId = packet.ControllerId,
                    battleHostEpoch = packet.BattleHostEpoch,
                    sequence = packet.Sequences[actionRow],
                    authorityRevision = action.AuthorityRevision,
                    equipmentRevision = action.EquipmentRevision,
                    hasEquipment = action.Equipment.HasValue,
                    mounted = action.IsMounted,
                    guardMode = action.GuardMode.ToString(),
                    defendFlags = action.DefendFlags.ToString(),
                    guardActionChannel = action.GuardActionChannel,
                    guardActionIsDefending = action.GuardActionIsDefending,
                    guardActionIsReaction = action.GuardActionIsReaction,
                    channel0 = new { index = action.Action0Index, name = name0, bytes = channel0Bytes },
                    channel1 = new { index = action.Action1Index, name = name1, bytes = channel1Bytes },
                });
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

    private void CountLocomotionChannel(int channel, string actionName, int bytes)
    {
        if (bytes == 0 || !IsLocomotionName(actionName))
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
            name = ReadActionName(index),
            type = agent.GetCurrentActionType(channel).ToString(),
            progress = agent.GetCurrentActionProgress(channel),
        };
    }

    private static string ReadActionName(int index) =>
        index < 0 ? "act_none" : AgentActionData.GetActionNameWithCode(index);

    private double ElapsedMilliseconds() =>
        1000d * (Stopwatch.GetTimestamp() - startedAt) / Stopwatch.Frequency;

    public string Write()
    {
        durationMilliseconds ??= ElapsedMilliseconds();
        var document = new
        {
            schema = "coop-battle-animation/1",
            startUtc,
            durationMilliseconds = durationMilliseconds.Value,
            agentIds,
            truncated,
            samples,
            reactions,
            sentActions,
            sentActionPackets,
            sentActionPacketBytes,
            packetReadError,
            locomotionChannelCounts,
            locomotionChannelBytes,
        };
        string temporaryPath = Path.Combine(Path.GetDirectoryName(path), $"{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (file)
            using (var writer = new StreamWriter(file))
                JsonSerializer.CreateDefault().Serialize(writer, document);

            File.Move(temporaryPath, path);
            return path;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
#endif
