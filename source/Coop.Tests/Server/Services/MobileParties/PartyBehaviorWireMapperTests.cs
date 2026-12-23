using Autofac;
using Coop.Api.Messaging;
using Common.Serialization;
using Coop.Core.Server.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.ObjectManager;
using GameInterface.Surrogates;
using Moq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.Services.MobileParties;

public class PartyBehaviorWireMapperTests
{
    private static readonly CampaignVec2 Destination = new CampaignVec2(new Vec2(412.5f, 318.25f), true);
    private static readonly CampaignVec2 Origin = new CampaignVec2(new Vec2(0f, 0f), false);
    private static readonly CampaignVec2 SameSpotAtSea = new CampaignVec2(new Vec2(412.5f, 318.25f), false);

    private readonly ICommonSerializer serializer;

    public PartyBehaviorWireMapperTests(ITestOutputHelper output)
    {
        new SurrogateCollection();
        serializer = new ServerTestComponent(output).Container.Resolve<ICommonSerializer>();
    }

    public static TheoryData<CampaignVec2, CampaignVec2> Points => new TheoryData<CampaignVec2, CampaignVec2>
    {
        { Destination, Destination },
        { Origin, Destination },
        { Destination, Origin },
        { SameSpotAtSea, SameSpotAtSea },
    };

    [Theory]
    [MemberData(nameof(Points))]
    public void TargetPoints_AreOmittedWhenTheyMatchAndRestoredOnReceive(CampaignVec2 targetPosition, CampaignVec2 moveTargetPoint)
    {
        var mapper = new PartyBehaviorWireMapper(Mock.Of<IObjectManager>());
        var sent = new PartyBehaviorUpdateData(
            null,
            AiBehavior.GoToPoint,
            null,
            Destination,
            new CampaignVec2(new Vec2(401.5f, 300.75f), true),
            AiBehavior.GoToPoint,
            targetPosition,
            MobileParty.NavigationType.Default)
        {
            MoveTargetPoint = moveTargetPoint,
        };

        Assert.True(mapper.TryToNetwork(sent, out var network));
        Assert.Equal(targetPosition == Destination, network.TargetPosition == null);
        Assert.Equal(moveTargetPoint == Destination, network.MoveTargetPoint == null);

        byte[] bytes = serializer.Serialize(new NetworkUpdatePartyBehavior(network));
        var message = Assert.IsType<NetworkUpdatePartyBehavior>(serializer.Deserialize<IMessage>(bytes));
        Assert.True(mapper.TryFromNetwork(message.BehaviorUpdateData, out var received));

        Assert.True(received.BestTargetPoint == Destination);
        Assert.True(received.TargetPosition == targetPosition);
        Assert.True(received.MoveTargetPoint == moveTargetPoint);
    }
}
