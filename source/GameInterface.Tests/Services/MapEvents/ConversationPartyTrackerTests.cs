using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using Moq;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class ConversationPartyTrackerTests
{
    [Theory]
    [InlineData("player-party", "member-party", "player-party", null, true)] // holds the party directly
    [InlineData("player-party", "leader-party", "player-party", "leader-party", true)] // holds its army leader
    [InlineData("player-party", "other-leader-party", "player-party", "leader-party", false)] // another army
    [InlineData("old-player-party", "member-party", "current-player-party", null, false)] // engager party moved on
    public void HoldsPartyOrItsArmy_RequiresTheSameEngagerPartyAndAHoldOnTheTargetOrItsArmyLeader(
        string heldEngagerPartyId,
        string heldPartyId,
        string queriedEngagerPartyId,
        string? leaderPartyId,
        bool expected)
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, heldEngagerPartyId, heldPartyId, wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, queriedEngagerPartyId, "member-party", leaderPartyId);

        Assert.Equal(expected, holdsParty);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void HoldsPartyOrItsArmy_WhenAnotherPeerHoldsTheMemberDirectly_ReturnsFalse()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var leaderHolder = new object();
        var memberHolder = new object();
        Assert.True(tracker.TryBeginEngagement(leaderHolder, "player-party", "leader-party", wasAiDisabled: false));
        Assert.True(tracker.TryBeginEngagement(memberHolder, "other-player-party", "member-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(leaderHolder, "player-party", "member-party", "leader-party");

        Assert.False(holdsParty);

        Assert.True(tracker.TryEndEngagement(leaderHolder, out _, out _, out _));
        Assert.True(tracker.TryEndEngagement(memberHolder, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void RefreshingSameEngagement_RecordsServerDetectedDefender()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();

        Assert.True(tracker.TryBeginEngagement(peer, "player-party", "bandit-party", false));
        Assert.True(tracker.TryBeginEngagement(peer, "player-party", "bandit-party", true, engagerIsDefender: true));
        Assert.True(tracker.TryGetEngagement(peer, out var engagement));
        Assert.True(engagement.EngagerIsDefender);
        Assert.False(engagement.WasAiDisabled);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void StaleRequestCannotEndRefreshedEngagement()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();

        Assert.True(tracker.TryBeginEngagement(
            peer,
            "player-party",
            "bandit-party",
            false,
            requestId: "older-request"));
        Assert.True(tracker.TryBeginEngagement(
            peer,
            "player-party",
            "bandit-party",
            true,
            requestId: "current-request"));

        Assert.False(tracker.TryEndEngagement(
            peer,
            out _,
            out _,
            out _,
            expectedRequestId: "older-request",
            requireRequestIdMatch: true));
        Assert.True(tracker.TryGetEngagement(peer, out var currentEngagement));
        Assert.Equal("current-request", currentEngagement.RequestId);

        Assert.True(tracker.TryEndEngagement(
            peer,
            out _,
            out _,
            out _,
            expectedRequestId: "current-request",
            requireRequestIdMatch: true));
        tracker.Dispose();
    }

    // A held party belongs to exactly one player. Server-side conversation outcomes are authorised
    // only as "this peer holds an engagement with this party", so a shared hold let two players each
    // apply the same one-shot result - two recruiters persuading one lord, both paying, the lord
    // defecting twice.
    [Fact]
    public void TryBeginEngagement_WhenPartyEngagedByAnotherPlayer_Fails()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var firstPlayer = new object();
        var secondPlayer = new object();

        Assert.True(tracker.TryBeginEngagement(firstPlayer, "player1", "lord1", wasAiDisabled: false));
        Assert.False(tracker.TryBeginEngagement(secondPlayer, "player2", "lord1", wasAiDisabled: true));
        Assert.False(tracker.TryGetEngagement(secondPlayer, out _));

        // The holder still owns it, and releasing frees the party for the next player.
        Assert.True(tracker.TryEndEngagement(firstPlayer, out _, out _, out var shouldRelease));
        Assert.True(shouldRelease);
        Assert.True(tracker.TryBeginEngagement(secondPlayer, "player2", "lord1", wasAiDisabled: false));

        Assert.True(tracker.TryEndEngagement(secondPlayer, out _, out _, out _));
        tracker.Dispose();
    }
}
