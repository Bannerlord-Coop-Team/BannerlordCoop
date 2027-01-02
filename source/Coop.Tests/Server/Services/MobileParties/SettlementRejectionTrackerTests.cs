using Common.Messaging;
using Coop.Api.Messaging;
using Common.Util;
using Coop.Core.Server.Services.MobileParties;
using GameInterface.Services.MobileParties.Messages;
using GameInterface.Services.ObjectManager;
using Moq;
using System;
using TaleWorlds.CampaignSystem.Party;
using Xunit;

namespace Coop.Tests.Server.Services.MobileParties;

/// <summary>Checks independent quiet periods and party cleanup with a controlled clock.</summary>
public class SettlementRejectionTrackerTests : IDisposable
{
    private readonly MessageBroker broker = new();
    private readonly Mock<IObjectManager> objects = new();
    private readonly SettlementRejectionTracker tracker;
    private long now;

    public SettlementRejectionTrackerTests()
    {
        tracker = new SettlementRejectionTracker(broker, objects.Object) { Timestamp = () => now };
    }

    public void Dispose()
    {
        tracker.Dispose();
        broker.Dispose();
    }

    [Fact]
    public void RepeatedApproach_OnlyStartsOverAfterAGapOrDestinationChange()
    {
        Assert.True(tracker.IsFirstRefusalOnApproach(1, 2));
        now += SettlementRejectionTracker.FreshApproachTicks - 1;
        Assert.False(tracker.IsFirstRefusalOnApproach(1, 2));
        now++;
        Assert.False(tracker.IsFirstRefusalOnApproach(1, 2));

        now += SettlementRejectionTracker.FreshApproachTicks;
        Assert.True(tracker.IsFirstRefusalOnApproach(1, 2));
        Assert.True(tracker.IsFirstRefusalOnApproach(1, 3));
    }

    [Fact]
    public void RepeatedReason_ExpiresExactlyOneIntervalAfterSend()
    {
        Assert.True(tracker.ShouldSend(1, 2, "too far"));
        now = SettlementRejectionTracker.RepeatedRejectionMessageTicks - 1;
        Assert.False(tracker.ShouldSend(1, 2, "too far"));
        now++;
        Assert.True(tracker.ShouldSend(1, 2, "too far"));
    }

    [Fact]
    public void SecondReason_DoesNotRestartFirstReasonsQuietPeriod()
    {
        Assert.True(tracker.ShouldSend(1, 2, "too far"));
        now = SettlementRejectionTracker.RepeatedRejectionMessageTicks / 2;
        Assert.True(tracker.ShouldSend(1, 2, "in battle"));
        Assert.False(tracker.ShouldSend(1, 2, "too far"));

        now = SettlementRejectionTracker.RepeatedRejectionMessageTicks;
        Assert.True(tracker.ShouldSend(1, 2, "too far"));
        Assert.False(tracker.ShouldSend(1, 2, "in battle"));
    }

    [Fact]
    public void DestroyedParty_ClearsOnlyItsOwnRejectionsAcrossSettlements()
    {
        var party = ObjectHelper.SkipConstructor<MobileParty>();
        uint partyId = 1;
        objects.Setup(manager => manager.TryGetHandle(party, out partyId)).Returns(true);
        Assert.True(tracker.ShouldSend(partyId, 2, "too far"));
        Assert.True(tracker.ShouldSend(partyId, 3, "too far"));
        Assert.True(tracker.ShouldSend(4, 2, "too far"));

        Assert.True(tracker.IsFirstRefusalOnApproach(partyId, 2));
        Assert.True(tracker.IsFirstRefusalOnApproach(4, 2));
        broker.Publish(this, new MobilePartyDestroyed(party));
        Assert.True(tracker.IsFirstRefusalOnApproach(partyId, 2));
        Assert.False(tracker.IsFirstRefusalOnApproach(4, 2));

        Assert.True(tracker.ShouldSend(partyId, 2, "too far"));
        Assert.True(tracker.ShouldSend(partyId, 3, "too far"));
        Assert.False(tracker.ShouldSend(4, 2, "too far"));
    }
}
