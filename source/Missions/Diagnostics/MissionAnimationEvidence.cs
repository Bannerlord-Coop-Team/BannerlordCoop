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

    public bool Truncated => truncated;
    public string PacketReadError => packetReadError;

    // The first Write fixes the duration and freezes the capture.
    private bool IsRecording => !durationMilliseconds.HasValue && Mission.Current == mission;

    public MissionAnimationEvidence(Mission mission, string path, HashSet<Guid> agentIds)
    {
        this.mission = mission;
        this.path = path;
        this.agentIds = agentIds;
    }

    public void Sample(INetworkAgentRegistry registry)
    {
        if (!IsRecording) return;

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
        if (!IsRecording) return;

        Guid affectedId = Guid.Empty;
        Guid affectorId = Guid.Empty;
        bool affectedKnown = affected != null && registry.TryGetCosmeticAgentId(affected, out affectedId);
        bool affectorKnown = affector != null && registry.TryGetCosmeticAgentId(affector, out affectorId);
        bool involvesSelected = (affectedKnown && agentIds.Contains(affectedId))
            || (affectorKnown && agentIds.Contains(affectorId));
        if (!involvesSelected) return;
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
        if (!IsRecording) return;

        sentActionPackets++;
        sentActionPacketBytes += wrapped.Length;
        if (packetReadError != null) return;

        try
        {
            RecordActionRows(packet, wrapped);
        }
        catch (Exception exception)
        {
            packetReadError = exception.ToString();
        }
    }

    private void RecordActionRows(AgentActionPacket packet, byte[] wrapped)
    {
        double milliseconds = ElapsedMilliseconds();
        var channelBytes = MeasureChannelBytes(wrapped);
        if (channelBytes.Count != packet.Actions.Length)
        {
            packetReadError = "Serialized action count differed from the packet.";
            return;
        }

        for (int row = 0; row < channelBytes.Count; row++)
        {
            AgentActionData action = packet.Actions[row];
            Guid id = packet.AgentIds[row];
            var (channel0Bytes, channel1Bytes) = channelBytes[row];
            string name0 = null;
            string name1 = null;
            // Locomotion totals cover every on-foot agent in the packet.
            if (!action.IsMounted)
            {
                name0 = ReadActionName(action.Action0Index);
                name1 = ReadActionName(action.Action1Index);
                CountLocomotionChannel(0, name0, channel0Bytes);
                CountLocomotionChannel(1, name1, channel1Bytes);
            }
            if (!agentIds.Contains(id)) continue;
            if (sentActions.Count == MaximumSamples)
            {
                truncated = true;
                continue;
            }
            if (action.IsMounted)
            {
                name0 = ReadActionName(action.Action0Index);
                name1 = ReadActionName(action.Action1Index);
            }
            sentActions.Add(new
            {
                milliseconds,
                agentId = id,
                controllerId = packet.ControllerId,
                battleHostEpoch = packet.BattleHostEpoch,
                sequence = packet.Sequences[row],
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
    }

    internal static IReadOnlyList<(int Channel0, int Channel1)> MeasureChannelBytes(byte[] wrapped)
    {
        ProtoBufSerializer.ReadWrapper(wrapped, out _, out int offset, out int length);
        var reader = ProtoReader.State.Create(new ReadOnlyMemory<byte>(wrapped, offset, length), null, null);
        var rows = new List<(int, int)>();
        try
        {
            int field;
            while ((field = reader.ReadFieldHeader()) != 0)
            {
                if (field != AgentActionPacket.ActionsField)
                {
                    reader.SkipField();
                    continue;
                }

                rows.Add(ReadActionChannelBytes(ref reader));
            }
            return rows;
        }
        finally
        {
            reader.Dispose();
        }
    }

    private static (int Channel0, int Channel1) ReadActionChannelBytes(ref ProtoReader.State reader)
    {
        var item = reader.StartSubItem();
        int channel0Bytes = 0;
        int channel1Bytes = 0;
        while (true)
        {
            long start = reader.GetPosition();
            int field = reader.ReadFieldHeader();
            if (field == 0) break;
            reader.SkipField();
            int bytes = (int)(reader.GetPosition() - start);
            switch (field)
            {
                case AgentActionData.Action0ProgressField:
                case AgentActionData.Action0FlagField:
                case AgentActionData.Action0IndexField:
                case AgentActionData.Action0SpeedField:
                    channel0Bytes += bytes;
                    break;
                case AgentActionData.Action1ProgressField:
                case AgentActionData.Action1FlagField:
                case AgentActionData.Action1IndexField:
                case AgentActionData.Action1SpeedField:
                    channel1Bytes += bytes;
                    break;
            }
        }
        reader.EndSubItem(item);
        return (channel0Bytes, channel1Bytes);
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
        MissionActionDiagnostics.ToMilliseconds(Stopwatch.GetTimestamp() - startedAt);

    public string Write()
    {
        // A retry uses the capture duration from the first stop.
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
