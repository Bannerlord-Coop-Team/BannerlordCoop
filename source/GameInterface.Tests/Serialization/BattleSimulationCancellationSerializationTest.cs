using System.IO;
using GameInterface.Services.MapEvents.Messages.Start;
using ProtoBuf;
using Xunit;

namespace GameInterface.Tests.Serialization;

public class BattleSimulationCancellationSerializationTest
{
    // Ensures the cancellation message keeps its fields after serialization.
    [Fact]
    public void NetworkCancelBattleSimulation_RoundTrips()
    {
        var original = new NetworkCancelBattleSimulation("mapEvent_1", "request_1");

        using var stream = new MemoryStream();
        Serializer.Serialize(stream, original);
        stream.Position = 0;

        var copy = Serializer.Deserialize<NetworkCancelBattleSimulation>(stream);

        Assert.Equal(original.MapEventId, copy.MapEventId);
        Assert.Equal(original.LateStartRequestId, copy.LateStartRequestId);
    }

    [Fact]
    public void NetworkBattleSimulationCancelled_RoundTrips()
    {
        var original = new NetworkBattleSimulationCancelled("mapEvent_1");
        
        using var stream = new MemoryStream();
        Serializer.Serialize(stream, original);
        stream.Position = 0;
        
        var copy = Serializer.Deserialize<NetworkBattleSimulationCancelled>(stream);
        Assert.Equal(original.MapEventId, copy.MapEventId);
    }
}