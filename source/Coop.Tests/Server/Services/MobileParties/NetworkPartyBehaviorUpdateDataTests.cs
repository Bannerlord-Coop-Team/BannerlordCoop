using Autofac;
using Common.Messaging;
using Common.Serialization;
using Coop.Core.Server.Services.MobileParties.Messages;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Surrogates;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using Xunit;
using Xunit.Abstractions;

namespace Coop.Tests.Server.Services.MobileParties;

public class NetworkPartyBehaviorUpdateDataTests
{
    private static readonly CampaignVec2 Destination = new CampaignVec2(new Vec2(412.5f, 318.25f), true);
    private static readonly CampaignVec2 OtherDestination = new CampaignVec2(new Vec2(250.5f, 120.25f), true);
    private static readonly CampaignVec2 Origin = new CampaignVec2(new Vec2(0f, 0f), false);
    private static readonly CampaignVec2 SameSpotAtSea = new CampaignVec2(new Vec2(412.5f, 318.25f), false);

    private readonly ICommonSerializer serializer;

    public NetworkPartyBehaviorUpdateDataTests(ITestOutputHelper output)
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
    public void RoundTrip_KeepsEveryTargetPoint(CampaignVec2 targetPosition, CampaignVec2 moveTargetPoint)
    {
        var sent = Update(targetPosition, moveTargetPoint);

        var received = RoundTrip(sent, out _);

        Assert.Equal(sent, received);
    }

    [Fact]
    public void MatchingTargetPoints_AreSentOnce()
    {
        RoundTrip(Update(Destination, Destination), out int matching);
        RoundTrip(Update(OtherDestination, Destination), out int otherTarget);
        RoundTrip(Update(Destination, OtherDestination), out int otherMoveTarget);

        Assert.True(matching < otherTarget);
        Assert.True(matching < otherMoveTarget);
    }

    private static NetworkPartyBehaviorUpdateData Update(CampaignVec2 targetPosition, CampaignVec2 moveTargetPoint) =>
        new NetworkPartyBehaviorUpdateData
        {
            MobilePartyId = 1200,
            NewAiBehavior = AiBehavior.GoToSettlement,
            InteractablePointId = 340,
            BestTargetPoint = Destination,
            PartyPosition = new CampaignVec2(new Vec2(401.5f, 300.75f), true),
            DefaultBehavior = AiBehavior.GoToSettlement,
            TargetPosition = targetPosition,
            DesiredAiNavigationType = MobileParty.NavigationType.Default,
            TargetSettlementId = 340,
            MoveTargetPoint = moveTargetPoint,
            PartyMoveMode = MoveModeType.Point,
        };

    private NetworkPartyBehaviorUpdateData RoundTrip(NetworkPartyBehaviorUpdateData data, out int size)
    {
        byte[] bytes = serializer.Serialize(new NetworkUpdatePartyBehavior(data));
        size = bytes.Length;
        return Assert.IsType<NetworkUpdatePartyBehavior>(serializer.Deserialize<IMessage>(bytes)).BehaviorUpdateData;
    }
}
