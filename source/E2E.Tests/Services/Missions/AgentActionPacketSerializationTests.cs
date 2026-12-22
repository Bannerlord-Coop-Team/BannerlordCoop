using Common.PacketHandlers;
using Common.Serialization;
using Common.Util;
using E2E.Tests.Environment.MockEngine;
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

        Assert.Equal(action1Index, result.GetActionSnapshot(1)?.Index);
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

    [Fact]
    public void AgentActionData_OmittedFootChannelDoesNotAffectSerializedBytes()
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out MirrorAgent mirror);
        mirror.Action1Index = 1500;
        var agentId = Guid.NewGuid();

        byte[] SerializeSnapshot()
        {
            var action = new AgentActionData(owner, new AgentActionData.ActionChannels(owner),
                Agent.MovementControlFlag.None, Agent.GuardMode.None,
                footLocomotion: AgentActionData.FootLocomotionChannels.Channel0
                    | AgentActionData.FootLocomotionChannels.Captured);
            return serializer.Serialize(
                new AgentActionPacket("owner", new[] { agentId }, new[] { action }, new[] { 1L }));
        }

        mirror.Action0Index = 1001;
        mirror.Action0Progress = 0.2f;
        byte[] first = SerializeSnapshot();
        mirror.Action0Index = 1002;
        mirror.Action0Progress = 0.8f;
        Assert.Equal(first, SerializeSnapshot());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AgentActionData_NativeGuardOmitsTheChannelIndex(int channel)
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out MirrorAgent mirror);
        mirror.Controller = AgentControllerType.Player;
        if (channel == 0)
        {
            mirror.Action0Index = 8;
            mirror.Action0CodeType = Agent.ActionCodeType.Guard;
        }
        else
        {
            mirror.Action1Index = 8;
            mirror.Action1CodeType = Agent.ActionCodeType.Guard;
        }

        var channels = new AgentActionData.ActionChannels(owner);
        var flags = Agent.MovementControlFlag.DefendBlock | Agent.MovementControlFlag.DefendLeft;
        var snapshot = new AgentActionData(owner, channels, flags, Agent.GuardMode.Left,
            guardReactionChannel: -1, action0Speed: null, action1Speed: null, capturedEquipment: null);
        var native = new AgentActionData(owner, channels, flags, Agent.GuardMode.Left,
            guardReactionChannel: -1, action0Speed: null, action1Speed: null, capturedEquipment: null, omittedGuardChannel: channel);
        int snapshotBytes = serializer.Serialize(Packet(snapshot)).Length;
        int nativeBytes = serializer.Serialize(Packet(native)).Length;
        Assert.Equal(snapshotBytes - 2, nativeBytes);

        AgentActionData result = RoundTrip(native);
        Assert.True(result.UsesNativeGuardPose);
        Assert.Equal(channel, result.GuardActionChannel);
        Assert.Null(result.GetActionSnapshot(channel));
        Assert.Equal(ActionIndexCache.act_none, result.GetActionSnapshot(1 - channel));
    }

    [Fact]
    public void AgentActionData_RoundTripsFootLocomotionAndNativeGuardOmissionsTogether()
    {
        using var fixture = new MissionEngineFixture();
        Agent owner = CreateAgent(out MirrorAgent mirror);
        mirror.Action0Index = 1001;
        mirror.Action1Index = 8;
        mirror.Action1CodeType = Agent.ActionCodeType.Guard;
        var action = new AgentActionData(owner, new AgentActionData.ActionChannels(owner),
            Agent.MovementControlFlag.DefendBlock | Agent.MovementControlFlag.DefendLeft, Agent.GuardMode.Left,
            guardReactionChannel: -1, action0Speed: null, action1Speed: null, capturedEquipment: null,
            omittedGuardChannel: 1,
            footLocomotion: AgentActionData.FootLocomotionChannels.Channel0
                | AgentActionData.FootLocomotionChannels.Captured,
            crouchMode: true);

        AgentActionData result = RoundTrip(action);

        Assert.True(result.UsesNativeGuardPose);
        Assert.Equal(1, result.GuardActionChannel);
        Assert.True(result.UsesFootLocomotion(0));
        Assert.False(result.UsesFootLocomotion(1));
        Assert.True(result.HasFootState);
        Assert.True(result.ShouldReleaseFootChannel(0));
        Assert.False(result.ShouldReleaseFootChannel(1));
        Assert.True(result.CrouchMode);
        Assert.Null(result.GetActionSnapshot(0));
        Assert.Null(result.GetActionSnapshot(1));
    }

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
