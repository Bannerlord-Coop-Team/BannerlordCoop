using Common.Messaging;
using Coop.Core.Server.Services.MobileParties;
using GameInterface.Services.MobileParties.Data;
using GameInterface.Services.ObjectManager;
using Moq;
using System;
using System.Diagnostics;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Server.Services.MobileParties;

public class PartyBehaviorSendTrackerTests
{
    private static NetworkPartyBehaviorUpdateData Update(MoveModeType mode, float position = 0, bool onLand = true) =>
        new NetworkPartyBehaviorUpdateData
        {
            MobilePartyId = 1,
            NewAiBehavior = AiBehavior.EngageParty,
            InteractablePointId = 2,
            DefaultBehavior = AiBehavior.EngageParty,
            OriginControllerId = "server",
            TargetPartyId = 2,
            PartyMoveMode = mode,
            MoveTargetPartyId = 2,
            PartyPosition = new CampaignVec2(new Vec2(position, 1), onLand),
            // Unset, these follow BestTargetPoint, so a test changing it would change all three
            TargetPosition = default,
            MoveTargetPoint = default,
        };

    private static NetworkPartyBehaviorUpdateData With(NetworkPartyBehaviorUpdateData data, string property, object value)
    {
        // Boxed on purpose so SetValue mutates this copy, which is unboxed below.
        object boxed = data;
        typeof(NetworkPartyBehaviorUpdateData).GetProperty(property).SetValue(boxed, value);
        return (NetworkPartyBehaviorUpdateData)boxed;
    }

    private static CampaignVec2 Point(float x) => new CampaignVec2(new Vec2(x, 0), true);

    private static PartyBehaviorSendTracker Tracker(Func<long> timestamp) => new PartyBehaviorSendTracker(
        Mock.Of<IMessageBroker>(), Mock.Of<IObjectManager>(), new PartyPositionAuthority(), timestamp);

    private static bool IsRedundant(NetworkPartyBehaviorUpdateData previous, NetworkPartyBehaviorUpdateData next) =>
        Tracker(() => 0).IsRedundantUpdate(previous, next);

    [Fact]
    public void MovingPartyPositionOnly_IsSuppressed()
    {
        Assert.True(IsRedundant(Update(MoveModeType.Point, position: 0), Update(MoveModeType.Point, position: 5)));
    }

    [Fact]
    public void HoldingPartyPosition_IsSent()
    {
        Assert.False(IsRedundant(Update(MoveModeType.Hold, position: 0), Update(MoveModeType.Hold, position: 5)));
    }

    [Fact]
    public void PositionCrossingLandAndSea_IsSent()
    {
        Assert.False(IsRedundant(Update(MoveModeType.Point, position: 0), Update(MoveModeType.Point, position: 5, onLand: false)));
    }

    [Theory]
    [InlineData(nameof(NetworkPartyBehaviorUpdateData.BestTargetPoint))]
    [InlineData(nameof(NetworkPartyBehaviorUpdateData.MoveTargetPoint))]
    [InlineData(nameof(NetworkPartyBehaviorUpdateData.TargetPosition))]
    public void ChasePoint_IsSuppressedOnlyWhenFollowingAParty(string point)
    {
        Assert.False(IsRedundant(Update(MoveModeType.Point), With(Update(MoveModeType.Point), point, Point(5))));
        Assert.True(IsRedundant(Update(MoveModeType.Party), With(Update(MoveModeType.Party, position: 5), point, Point(5))));
    }

    [Theory]
    [InlineData(nameof(NetworkPartyBehaviorUpdateData.ForcePosition))]
    [InlineData(nameof(NetworkPartyBehaviorUpdateData.ResetMovementToHold))]
    public void ForcedUpdate_IsSentWhenOnlyPositionChanged(string flag)
    {
        var previous = With(Update(MoveModeType.Point, position: 0), flag, true);
        var next = With(Update(MoveModeType.Point, position: 5), flag, true);

        Assert.False(IsRedundant(previous, next));
    }

    [Fact]
    public void RedundantUpdate_IsSentAfterHeartbeat()
    {
        long now = 0;
        long heartbeat = (long)(PartyBehaviorSendTracker.RedundantUpdateHeartbeat.TotalSeconds * Stopwatch.Frequency);
        var tracker = Tracker(() => now);

        Assert.True(tracker.ShouldSend(Update(MoveModeType.Point)));
        now = heartbeat - 1;
        Assert.False(tracker.ShouldSend(Update(MoveModeType.Point)));
        now = heartbeat;
        Assert.True(tracker.ShouldSend(Update(MoveModeType.Point)));
    }

    // Guards the comparison: any field outside the points and position, added now or later, must force a send.
    [Fact]
    public void AnyOtherFieldChange_IsSent()
    {
        string[] pointFields =
        {
            nameof(NetworkPartyBehaviorUpdateData.BestTargetPoint),
            nameof(NetworkPartyBehaviorUpdateData.MoveTargetPoint),
            nameof(NetworkPartyBehaviorUpdateData.TargetPosition),
            nameof(NetworkPartyBehaviorUpdateData.PartyPosition),
        };

        foreach (var property in typeof(NetworkPartyBehaviorUpdateData).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Array.IndexOf(pointFields, property.Name) >= 0) continue;

            var previous = Update(MoveModeType.Party);
            var next = With(previous, property.Name, Changed(property.GetValue(previous)));

            Assert.False(IsRedundant(previous, next), $"{property.Name} change was suppressed");
        }
    }

    private static object Changed(object value) => value switch
    {
        uint u => u + 100,
        bool b => !b,
        string s => s + "x",
        AiBehavior behavior => behavior == AiBehavior.Hold ? AiBehavior.GoToPoint : AiBehavior.Hold,
        MoveModeType mode => mode == MoveModeType.Point ? MoveModeType.Hold : MoveModeType.Point,
        MobileParty.NavigationType navigation => navigation == MobileParty.NavigationType.Naval
            ? MobileParty.NavigationType.Default
            : MobileParty.NavigationType.Naval,
        _ => throw new InvalidOperationException($"No change defined for {value.GetType()}"),
    };
}
