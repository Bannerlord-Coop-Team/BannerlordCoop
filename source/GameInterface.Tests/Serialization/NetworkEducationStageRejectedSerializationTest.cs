using System.IO;
using GameInterface.Services.Education.Messages;
using ProtoBuf;
using Xunit;

namespace GameInterface.Tests.Serialization;

public class NetworkEducationStageRejectedSerializationTest
{
    [Fact]
    public void NetworkEducationStageRejected_RoundTrip_PreservesChildHandleAndReason()
    {
        var original = new NetworkEducationStageRejected(42, EducationStageUpdateResult.StageChanged);

        using var stream = new MemoryStream();
        Serializer.Serialize(stream, original);
        stream.Position = 0;

        var copy = Serializer.Deserialize<NetworkEducationStageRejected>(stream);

        Assert.Equal(original.ChildHandle, copy.ChildHandle);
        Assert.Equal(original.Reason, copy.Reason);
    }
}
