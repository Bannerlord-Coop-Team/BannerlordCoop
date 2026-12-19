using GameInterface.Services.MapEvents.Messages.Start;
using GameInterface.Surrogates;
using ProtoBuf.Meta;
using System.IO;
using TaleWorlds.Library;
using Xunit;

namespace GameInterface.Tests.Serialization;

public class NetworkBattleStartSerializationTest
{
    public NetworkBattleStartSerializationTest()
    {
        _ = new SurrogateCollection();
    }

    [Fact]
    public void Request_RoundTrip_PreservesFields()
    {
        // Index 0 is a real scene index, so it must round trip as 0 and not as no patch.
        var original = new NetworkBattleStartRequest("req-1", 1, "mapEvent-7", "attacker-42", 0, new Vec2(0.25f, 0.75f));

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            RuntimeTypeModel.Default.Serialize(ms, original);
            bytes = ms.ToArray();
        }

        Assert.NotEmpty(bytes);

        NetworkBattleStartRequest result;
        using (var ms = new MemoryStream(bytes))
        {
            result = (NetworkBattleStartRequest)RuntimeTypeModel.Default.Deserialize(ms, null, typeof(NetworkBattleStartRequest));
        }

        Assert.Equal("req-1", result.RequestId);
        Assert.Equal(1, result.Mode);
        Assert.Equal("mapEvent-7", result.MapEventId);
        Assert.Equal("attacker-42", result.AttackerPartyId);
        Assert.Equal(0, result.MapPatchSceneIndex);
        Assert.Equal(0.25f, result.MapPatchCoordinates.X);
        Assert.Equal(0.75f, result.MapPatchCoordinates.Y);
    }

    [Fact]
    public void Request_WithoutMapPatch_RoundTripsAsNoPatch()
    {
        var original = new NetworkBattleStartRequest("req-1", 0, "mapEvent-7", "attacker-42");

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            RuntimeTypeModel.Default.Serialize(ms, original);
            bytes = ms.ToArray();
        }

        NetworkBattleStartRequest result;
        using (var ms = new MemoryStream(bytes))
        {
            result = (NetworkBattleStartRequest)RuntimeTypeModel.Default.Deserialize(ms, null, typeof(NetworkBattleStartRequest));
        }

        Assert.Null(result.MapPatchSceneIndex);
    }

    [Fact]
    public void Reply_RoundTrip_PreservesFields()
    {
        var original = new NetworkBattleStartReply("req-1", true);

        byte[] bytes;
        using (var ms = new MemoryStream())
        {
            RuntimeTypeModel.Default.Serialize(ms, original);
            bytes = ms.ToArray();
        }

        Assert.NotEmpty(bytes);

        NetworkBattleStartReply result;
        using (var ms = new MemoryStream(bytes))
        {
            result = (NetworkBattleStartReply)RuntimeTypeModel.Default.Deserialize(ms, null, typeof(NetworkBattleStartReply));
        }

        Assert.Equal("req-1", result.RequestId);
        Assert.True(result.Accepted);
    }
}
