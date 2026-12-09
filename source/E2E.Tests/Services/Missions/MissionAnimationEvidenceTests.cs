#if DEBUG
using Common.Serialization;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
using GameInterface.Surrogates;
using HarmonyLib;
using Missions.Agents.Packets;
using Missions.Diagnostics;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;
using Path = System.IO.Path;

namespace E2E.Tests.Services.Missions;

public class MissionAnimationEvidenceTests
{
    [Fact]
    public void MeasureChannelBytes_CountsBothChannelsInWireOrder()
    {
        byte[] payload = Convert.FromHexString(
            "1215" +                       // Wrapper data
            "1A0141" +                     // Controller ID
            "12090D0000803F30013801" +      // Channel 0 progress, channel 1 index, movement flag
            "1205750000803F");              // Channel 1 speed only

        Assert.Equal(new[] { (5, 2), (0, 5) }, MissionAnimationEvidence.MeasureChannelBytes(payload));
    }

    [Fact]
    public void RecordSent_RecordsSelectedRowsAndCountsOnlyFootLocomotion()
    {
        using var fixture = new MissionEngineFixture();
        Agent selected = CreateAgent(out MirrorAgent selectedMirror);
        selectedMirror.Action0Index = 1401;
        selectedMirror.Action0Progress = 0.25f;
        selectedMirror.Action0Flags = (AnimFlags)1;
        selectedMirror.Action1Index = 1402;
        selectedMirror.Action1Progress = 0.1f;
        Agent otherFoot = CreateAgent(out MirrorAgent footMirror);
        footMirror.Action1Index = 1403;
        Agent mounted = CreateAgent(out MirrorAgent mountedMirror);
        mountedMirror.Action0Index = 1401;
        mountedMirror.Action1Index = 1403;
        mountedMirror.MountAgent = CreateAgent(out _);

        AgentActionPacket packet = Packet(new AgentActionData(selected),
            new AgentActionData(otherFoot), new AgentActionData(mounted));
        byte[] payload = Serialize(packet);
        string path = Path.Combine(Path.GetTempPath(), $"coop-animation-{Guid.NewGuid():N}.json");
        var harmony = new Harmony($"{nameof(MissionAnimationEvidenceTests)}.{Guid.NewGuid()}");
        var target = AccessTools.Method(typeof(AgentActionData), nameof(AgentActionData.GetActionNameWithCode));
        harmony.Patch(target, postfix: new HarmonyMethod(
            typeof(MissionAnimationEvidenceTests), nameof(ReadAnimationEvidenceActionName)));
        try
        {
            var selectedIds = new HashSet<Guid> { packet.AgentIds[0] };
            var evidence = new MissionAnimationEvidence(Mission.Current, path, selectedIds);
            evidence.RecordSent(packet, payload);
            JObject result = JObject.Parse(File.ReadAllText(evidence.Write()));

            Assert.Equal(JTokenType.Null, result["packetReadError"]!.Type);
            Assert.Equal(payload.Length, result.Value<int>("sentActionPacketBytes"));
            Assert.Equal(new[] { 1, 1 }, result["locomotionChannelCounts"]!.Values<int>());
            Assert.Equal(new[] { 15, 8 }, result["locomotionChannelBytes"]!.Values<int>());
            JToken action = Assert.Single(Assert.IsType<JArray>(result["sentActions"]));
            Assert.Equal(packet.AgentIds[0].ToString("D"), action.Value<string>("agentId"));
            Assert.Equal("act_run_forward_unarmed", action["channel0"]!.Value<string>("name"));
            Assert.Equal(15, action["channel0"]!.Value<int>("bytes"));
            Assert.Equal("act_ready_slashright_onehanded", action["channel1"]!.Value<string>("name"));
            Assert.Equal(13, action["channel1"]!.Value<int>("bytes"));
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            File.Delete(path);
        }
    }

    [Fact]
    public void AnimationTrace_RetryAfterFailedStopWritesTheFrozenCapture()
    {
        using var fixture = new MissionEngineFixture();
        AgentActionPacket packet = Packet(new AgentActionData(CreateAgent(out _)));
        byte[] payload = Serialize(packet);
        string folder = Path.Combine(Path.GetTempPath(), $"coop-animation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "trace.json");
        const string existingContent = "Existing trace";
        MissionActionDiagnostics.StartAnimationTrace(path, packet.AgentIds);
        try
        {
            MissionActionDiagnostics.RecordAnimationEvidenceSent(packet, payload);
            File.WriteAllText(path, existingContent);

            Assert.Throws<IOException>(() => MissionActionDiagnostics.SnapshotAnimationTrace(stop: true));
            Assert.Equal(existingContent, File.ReadAllText(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(folder)));

            MissionActionDiagnostics.RecordAnimationEvidenceSent(packet, payload);
            File.Delete(path);
            JObject stop = JObject.Parse(MissionActionDiagnostics.SnapshotAnimationTrace(stop: true));
            Assert.Equal(path, stop.Value<string>("evidenceFile"));
            JObject evidence = JObject.Parse(File.ReadAllText(path));
            Assert.Equal(1, evidence.Value<int>("sentActionPackets"));
            Assert.Equal(payload.Length, evidence.Value<int>("sentActionPacketBytes"));
        }
        finally
        {
            MissionActionDiagnostics.StartAnimationTrace();
            MissionActionDiagnostics.SnapshotAnimationTrace(stop: true);
            File.Delete(path);
            Directory.Delete(folder);
        }
    }

    private static byte[] Serialize(AgentActionPacket packet)
    {
        _ = new SurrogateCollection();
        return new ProtoBufSerializer(new SerializableTypeMapper()).Serialize(packet);
    }

    private static AgentActionPacket Packet(params AgentActionData[] actions) => new(
        "owner", actions.Select(_ => Guid.NewGuid()).ToArray(), actions,
        Enumerable.Range(1, actions.Length).Select(sequence => (long)sequence).ToArray());

    private static Agent CreateAgent(out MirrorAgent mirror)
    {
        var agent = ObjectHelper.SkipConstructor<Agent>();
        mirror = new MirrorAgent { Controller = AgentControllerType.None };
        AgentMirror.Bind(agent, mirror);
        return agent;
    }

    private static void ReadAnimationEvidenceActionName(int actionCode, ref string __result)
    {
        if (actionCode == 1401)
            __result = "act_run_forward_unarmed";
        else if (actionCode == 1402)
            __result = "act_ready_slashright_onehanded";
        else if (actionCode == 1403)
            __result = "act_walk_forward";
    }
}
#endif
