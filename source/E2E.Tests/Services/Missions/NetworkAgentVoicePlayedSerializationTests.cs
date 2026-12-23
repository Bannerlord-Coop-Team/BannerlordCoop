using Coop.Api.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using Missions.Agents.Messages;
using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace E2E.Tests.Services.Missions;

/// <summary>
/// Regression coverage for the player-order voice serialization boundary.
/// </summary>
public class NetworkAgentVoicePlayedSerializationTests
{
    [Fact]
    public void NetworkAgentVoicePlayed_RoundTripsAgentVoiceTypeAndSample()
    {
        var original = new NetworkAgentVoicePlayed(Guid.NewGuid(), "Charge", "rick_charge_03");
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        MessagePacket packet = MessagePacket.Create(original, serializer);

        var result = Assert.IsType<NetworkAgentVoicePlayed>(serializer.Deserialize<IMessage>(packet.Data));

        Assert.Equal(original.AgentId, result.AgentId);
        Assert.Equal("Charge", result.VoiceTypeId);
        Assert.Equal("rick_charge_03", result.SampleName);
    }

    [Fact]
    public void NetworkAgentVoicePlayed_RoundTripsVanillaFallback()
    {
        var original = new NetworkAgentVoicePlayed(Guid.NewGuid(), "AttackGate", null);
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        MessagePacket packet = MessagePacket.Create(original, serializer);

        var result = Assert.IsType<NetworkAgentVoicePlayed>(serializer.Deserialize<IMessage>(packet.Data));

        Assert.Equal(original.AgentId, result.AgentId);
        Assert.Equal("AttackGate", result.VoiceTypeId);
        Assert.Null(result.SampleName);
        Assert.Null(result.Gesture);
    }

    [Theory]
    [InlineData(OrderType.FollowMe, "Follow", "rick_follow_03", WeaponClass.TwoHandedSword, true, false)]
    [InlineData(OrderType.FormWider, null, null, WeaponClass.OneHandedSword, false, true)]
    [InlineData(OrderType.Move, "Move", null, WeaponClass.Undefined, false, false)]
    public void NetworkAgentVoicePlayed_RoundTripsOrderPresentation(
        OrderType order, string? voiceTypeId, string? sampleName, WeaponClass weaponClass,
        bool isMounted, bool isLeftStance)
    {
        var original = new NetworkAgentVoicePlayed(Guid.NewGuid(), voiceTypeId, sampleName,
            new OrderGestureData(order, weaponClass, isMounted, isLeftStance));
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        MessagePacket packet = MessagePacket.Create(original, serializer);

        var result = Assert.IsType<NetworkAgentVoicePlayed>(serializer.Deserialize<IMessage>(packet.Data));

        Assert.Equal(original.AgentId, result.AgentId);
        Assert.Equal(voiceTypeId, result.VoiceTypeId);
        Assert.Equal(sampleName, result.SampleName);
        var gesture = Assert.IsType<OrderGestureData>(result.Gesture);
        Assert.Equal(order, gesture.Order);
        Assert.Equal(weaponClass, gesture.WeaponClass);
        Assert.Equal(isMounted, gesture.IsMounted);
        Assert.Equal(isLeftStance, gesture.IsLeftStance);
    }
}
