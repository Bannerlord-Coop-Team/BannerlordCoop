using GameInterface.Services.CampaignService.Data;
using ProtoBuf;
using Xunit;

namespace GameInterface.Tests.Services.CampaignService;

public class ServerOptionsTests
{
    // The join save is the only way the flag reaches a client, so a dropped field would silently skip the resume popup.
    [Fact]
    public void ServerOptions_RoundTrip_KeepsWorldStartsOffered()
    {
        var received = Serializer.DeepClone(new ServerOptions(3, true));

        Assert.Equal(3, received.PlayerReceivedDamage);
        Assert.True(received.WorldStartsOffered);
    }
}
