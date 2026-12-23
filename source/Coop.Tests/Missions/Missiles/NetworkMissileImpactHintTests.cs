using Coop.Api.Messaging;
using Common.PacketHandlers;
using Common.Serialization;
using GameInterface.Surrogates;
using Missions.Missiles.Message;
using System;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Missions.Missiles;

/// <summary>Wire checks for <see cref="NetworkMissileImpactHint"/>.</summary>
public class NetworkMissileImpactHintTests
{
    [Fact]
    public void ImpactHint_RoundTripsEveryField()
    {
        _ = new SurrogateCollection();
        var serializer = new ProtoBufSerializer(new SerializableTypeMapper());
        var original = new NetworkMissileImpactHint(
            Guid.NewGuid(), 1234L, Guid.NewGuid(), isMount: true, new Vec3(48.2f, -31.7f, 9.4f));

        MessagePacket packet = MessagePacket.Create(original, serializer);
        var result = Assert.IsType<NetworkMissileImpactHint>(serializer.Deserialize<IMessage>(packet.Data));

        Assert.Equal(original.AttackerAgentId, result.AttackerAgentId);
        Assert.Equal(original.MissileShotSequence, result.MissileShotSequence);
        Assert.Equal(original.VictimAgentId, result.VictimAgentId);
        Assert.True(result.IsMount);
        Assert.Equal(original.ImpactVelocity, result.ImpactVelocity);
    }
}
