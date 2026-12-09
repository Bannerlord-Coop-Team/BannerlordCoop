using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
#if DEBUG
using HarmonyLib;
using Missions.Diagnostics;
using Newtonsoft.Json.Linq;
using System.IO;
#endif
using GameInterface.Surrogates;
using Missions.Agents.Packets;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace E2E.Tests.Services.Missions;

public class AgentActionPacketSerializationTests
{
    private readonly ProtoBufSerializer serializer = new ProtoBufSerializer(new SerializableTypeMapper());

    public AgentActionPacketSerializationTests()
    {
        _ = new SurrogateCollection();
    }

    [Fact]
    public void AgentActionPacket_RoundTripsBattleHostEpoch()
    {
        var original = new AgentActionPacket(
            "battle-host",
            Array.Empty<Guid>(),
            Array.Empty<AgentActionData>(),
            Array.Empty<long>(),
            battleHostEpoch: 7);

        byte[] wire = serializer.Serialize(original);
        var result = Assert.IsType<AgentActionPacket>(
            serializer.Deserialize<IPacket>(wire));

        Assert.Equal("battle-host", result.ControllerId);
        Assert.Equal(7, result.BattleHostEpoch);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(int.MaxValue)]
    public void AgentActionData_RoundTripsAction1Index(int action1Index)
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out MirrorAgent mirror);
        mirror.Action1Index = action1Index;

        AgentActionData result = RoundTrip(new AgentActionData(owner));

        Assert.Equal(action1Index, result.Action1Index);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void AgentActionData_RoundTripsGuardChannels(int channel)
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out _);
        // Only a mounted agent has a guard presentation channel.
        if (channel >= 0) new MockMission().SpawnMount(owner);

        AgentActionData result = RoundTrip(new AgentActionData(
            owner,
            new AgentActionData.ActionChannels(owner),
            Agent.MovementControlFlag.None,
            Agent.GuardMode.None,
            guardReactionChannel: channel));

        Assert.Equal(channel, result.GuardPresentationChannel);
        Assert.Equal(channel, result.GuardActionChannel);
        Assert.Equal(channel >= 0, result.GuardActionIsReaction);
    }

    [Fact]
    public void AgentActionData_WritesNoBytesForAnEmptyActionChannel()
    {
        using var fixture = new MissionEngineFixture();
        Agent idle = CreateAgent(out _);
        Agent acting = CreateAgent(out MirrorAgent actingMirror);
        actingMirror.Action1Index = 0;

        int idleBytes = serializer.Serialize(Packet(new AgentActionData(idle))).Length;
        int actingBytes = serializer.Serialize(Packet(new AgentActionData(acting))).Length;

        // act_none (-1) shifts to the omitted default; action 0 costs a tag and a one-byte value.
        Assert.Equal(actingBytes - 2, idleBytes);
    }

#if DEBUG
    [Fact]
    public void AnimationEvidence_CountsSerializedFootLocomotionFields()
    {
        using var fixture = new MissionEngineFixture();
        Agent agent = CreateAgent(out MirrorAgent mirror);
        mirror.Action0Index = 1401;
        mirror.Action0Progress = 0.25f;
        mirror.Action0Flags = (AnimFlags)1;
        mirror.Action1Index = 1402;
        mirror.Action1Progress = 0.1f;
        AgentActionPacket packet = Packet(new AgentActionData(agent));
        byte[] payload = serializer.Serialize(packet);
        string path = Path.Combine(Path.GetTempPath(), $"coop-animation-{Guid.NewGuid():N}.json");
        var harmony = new Harmony($"{nameof(AnimationEvidence_CountsSerializedFootLocomotionFields)}.{Guid.NewGuid()}");
        var target = AccessTools.Method(typeof(AgentActionData), "GetActionNameWithCode");
        harmony.Patch(target, postfix: new HarmonyMethod(
            typeof(AgentActionPacketSerializationTests), nameof(ReadAnimationEvidenceActionName)));
        try
        {
            var evidence = new MissionAnimationEvidence(Mission.Current, path, packet.AgentIds);
            evidence.RecordSent(packet, payload);
            JObject result = JObject.Parse(File.ReadAllText(evidence.Write()));

            Assert.Equal(JTokenType.Null, result["packetReadError"]!.Type);
            Assert.Equal(payload.Length, result.Value<int>("sentActionPacketBytes"));
            Assert.Equal(new[] { 1, 0 }, result["locomotionChannelCounts"]!.Values<int>());
            // Tag and varint for index and flags, plus tag and fixed32 for progress and speed.
            Assert.Equal(new[] { 15, 0 }, result["locomotionChannelBytes"]!.Values<int>());
            JToken action = Assert.Single(Assert.IsType<JArray>(result["sentActions"]));
            Assert.Equal(packet.AgentIds[0].ToString("D"), action.Value<string>("agentId"));
            Assert.Equal("act_run_forward_unarmed", action["channel0"]!.Value<string>("name"));
            Assert.Equal(15, action["channel0"]!.Value<int>("bytes"));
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
        byte[] payload = serializer.Serialize(packet);
        string folder = Path.Combine(Path.GetTempPath(), $"coop-animation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "trace.json");
        const string existingContent = "Existing trace";
        MissionActionDiagnostics.StartAnimationTrace(path, packet.AgentIds);
        try
        {
            MissionActionDiagnostics.RecordActionPacketSent(packet, payload);
            File.WriteAllText(path, existingContent);

            Assert.Throws<IOException>(() => MissionActionDiagnostics.SnapshotAnimationTrace(stop: true));
            Assert.Equal(existingContent, File.ReadAllText(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(folder)));

            MissionActionDiagnostics.RecordActionPacketSent(packet, payload);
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

    private static void ReadAnimationEvidenceActionName(int actionCode, ref string __result)
    {
        if (actionCode == 1401)
            __result = "act_run_forward_unarmed";
        else if (actionCode == 1402)
            __result = "act_ready_slashright_onehanded";
    }
#endif

    [Theory]
    [InlineData(EquipmentIndex.None, EquipmentIndex.None)]
    [InlineData(EquipmentIndex.Weapon0, EquipmentIndex.None)]
    [InlineData(EquipmentIndex.ExtraWeaponSlot, EquipmentIndex.Weapon1)]
    public void AgentEquipmentData_RoundTripsWieldedHands(EquipmentIndex mainHand, EquipmentIndex offHand)
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out _);
        var equipment = new AgentEquipmentData(mainHand, offHand, 0);

        AgentActionData result = RoundTrip(new AgentActionData(owner).WithEquipment(1, equipment));

        Assert.Equal((int)mainHand, result.Equipment.Value.MainHandIndex);
        Assert.Equal((int)offHand, result.Equipment.Value.OffHandIndex);
        Assert.Equal(equipment, result.Equipment.Value);
    }

    [Fact]
    public void AgentEquipmentData_EmptyArrowAmmoArrivesAsNull()
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out _);
        var equipment = new AgentEquipmentData(
            EquipmentIndex.None,
            EquipmentIndex.None,
            0,
            arrowAmmo: Array.Empty<AgentArrowAmmoData>());

        AgentActionData result = RoundTrip(new AgentActionData(owner).WithEquipment(1, equipment));

        // protobuf-net writes nothing for an empty struct array, so readers must treat null as empty.
        Assert.Null(result.Equipment.Value.ArrowAmmo);
        Assert.Equal(equipment, result.Equipment.Value);
    }

    private AgentActionData RoundTrip(AgentActionData action)
    {
        byte[] wire = serializer.Serialize(Packet(action));
        var result = Assert.IsType<AgentActionPacket>(serializer.Deserialize<IPacket>(wire));
        return Assert.Single(result.Actions);
    }

    private static AgentActionPacket Packet(AgentActionData action) =>
        new AgentActionPacket("owner", new[] { Guid.NewGuid() }, new[] { action }, new[] { 1L });

    // Binds a skip-ctor agent to a mirror so the fixture shims serve its state.
    private static Agent CreateAgent(out MirrorAgent mirror)
    {
        var agent = ObjectHelper.SkipConstructor<Agent>();
        mirror = new MirrorAgent { Controller = AgentControllerType.None };
        AgentMirror.Bind(agent, mirror);
        return agent;
    }
}
