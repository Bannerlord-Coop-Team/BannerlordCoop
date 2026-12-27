using Coop.Api.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using GameInterface.Surrogates;
using Missions.Agents.Messages;
using System;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Missions.Agents;

/// <summary>Wire checks for blood in <see cref="NetworkMeleeHitPresentation"/>.</summary>
public class NetworkMeleeHitPresentationTests
{
    public NetworkMeleeHitPresentationTests()
    {
        _ = new SurrogateCollection();
    }

    [Fact]
    public void Blood_DefaultShieldSoundFields_ShrinkThePacketBy18Bytes()
    {
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        Guid victimId = Guid.NewGuid();
        var blood = NetworkMeleeHitPresentation.Blood(
            victimId, isMount: true, collisionBoneIndex: 13, strength: 0.6f);
        var withShieldFields = new NetworkMeleeHitPresentation(
            victimId, isMount: true, MeleeHitPresentationKind.Blood, collisionBoneIndex: 13,
            new Vec3(48.2f, -31.7f, 9.4f), WeaponClass.OneHandedSword, physicsMaterialIndex: 7, strength: 0.6f);

        byte[] bloodData = MessagePacket.Create(blood, serializer).Data;
        var result = Assert.IsType<NetworkMeleeHitPresentation>(serializer.Deserialize<IMessage>(bloodData));

        Assert.Equal(victimId, result.VictimAgentId);
        Assert.True(result.IsMount);
        Assert.Equal(MeleeHitPresentationKind.Blood, result.Kind);
        Assert.Equal(13, result.CollisionBoneIndex);
        Assert.Equal(0.6f, result.Strength);

        int bloodSize = bloodData.Length;
        int fullSize = MessagePacket.Create(withShieldFields, serializer).Data.Length;
        // 41 B against 59 B: the weapon class and material drop out, and the position shrinks to an empty field.
        Assert.Equal(18, fullSize - bloodSize);
    }
}
