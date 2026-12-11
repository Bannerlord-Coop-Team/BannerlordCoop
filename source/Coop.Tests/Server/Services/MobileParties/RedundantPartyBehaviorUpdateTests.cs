using Coop.Core.Server.Services.MobileParties.PacketHandlers;
using GameInterface.Services.MobileParties.Data;
using System;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using Xunit;

namespace Coop.Tests.Server.Services.MobileParties;

public class RedundantPartyBehaviorUpdateTests
{
    private static readonly TimeSpan WithinHeartbeat = TimeSpan.FromMilliseconds(100);

    private static NetworkPartyBehaviorUpdateData Update(MoveModeType mode, float target = 0, float position = 0, bool onLand = true) =>
        new NetworkPartyBehaviorUpdateData
        {
            MobilePartyId = 1,
            NewAiBehavior = AiBehavior.EngageParty,
            InteractablePointId = 2,
            DefaultBehavior = AiBehavior.EngageParty,
            TargetPartyId = 2,
            PartyMoveMode = mode,
            MoveTargetPartyId = 2,
            BestTargetPoint = new CampaignVec2(new Vec2(target, 0), true),
            MoveTargetPoint = new CampaignVec2(new Vec2(target, 0), true),
            TargetPosition = new CampaignVec2(new Vec2(target, 0), true),
            PartyPosition = new CampaignVec2(new Vec2(position, 1), onLand),
        };

    private static bool IsRedundant(NetworkPartyBehaviorUpdateData previous, NetworkPartyBehaviorUpdateData next) =>
        RequestMobilePartyBehaviorPacketHandler.IsRedundantUpdate(previous, next, WithinHeartbeat);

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

    [Fact]
    public void ChasePoint_IsSuppressedOnlyWhenFollowingAParty()
    {
        Assert.True(IsRedundant(Update(MoveModeType.Party, target: 0), Update(MoveModeType.Party, target: 5)));
        Assert.False(IsRedundant(Update(MoveModeType.Point, target: 0), Update(MoveModeType.Point, target: 5)));
    }

    [Fact]
    public void RedundantUpdate_IsSentAfterHeartbeat()
    {
        Assert.False(RequestMobilePartyBehaviorPacketHandler.IsRedundantUpdate(
            Update(MoveModeType.Point), Update(MoveModeType.Point), RequestMobilePartyBehaviorPacketHandler.RedundantUpdateHeartbeat));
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

            object next = Update(MoveModeType.Party);
            property.SetValue(next, Changed(property.GetValue(next)));

            Assert.False(IsRedundant(Update(MoveModeType.Party), (NetworkPartyBehaviorUpdateData)next), $"{property.Name} change was suppressed");
        }
    }

    private static object Changed(object value) => value switch
    {
        uint u => u + 100,
        bool b => !b,
        string s => s + "x",
        null => "controller",
        AiBehavior behavior => behavior == AiBehavior.Hold ? AiBehavior.GoToPoint : AiBehavior.Hold,
        MoveModeType mode => mode == MoveModeType.Point ? MoveModeType.Hold : MoveModeType.Point,
        MobileParty.NavigationType navigation => navigation == MobileParty.NavigationType.Naval
            ? MobileParty.NavigationType.Default
            : MobileParty.NavigationType.Naval,
        _ => throw new InvalidOperationException($"No change defined for {value.GetType()}"),
    };
}
