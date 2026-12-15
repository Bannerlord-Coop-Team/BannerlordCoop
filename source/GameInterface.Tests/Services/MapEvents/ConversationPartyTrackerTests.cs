using GameInterface.Services.MapEvents;
using GameInterface.Services.ObjectManager;
using Moq;
using Xunit;

namespace GameInterface.Tests.Services.MapEvents;

public class ConversationPartyTrackerTests
{
    [Fact]
    public void HoldsPartyOrItsArmy_WhenPeerHoldsPartyDirectly_ReturnsTrue()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, "player-party", "member-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, "player-party", "member-party", leaderPartyId: null);

        Assert.True(holdsParty);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void HoldsPartyOrItsArmy_WhenPeerHoldsAttachedMembersLeader_ReturnsTrue()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, "player-party", "leader-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, "player-party", "member-party", "leader-party");

        Assert.True(holdsParty);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void HoldsPartyOrItsArmy_WhenPeerHoldsAnotherArmysLeader_ReturnsFalse()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, "player-party", "other-leader-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, "player-party", "member-party", "leader-party");

        Assert.False(holdsParty);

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
    public void HoldsPartyOrItsArmy_WhenEngagerPartyDiffersFromTheHold_ReturnsFalse()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, "old-player-party", "member-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, "current-player-party", "member-party", leaderPartyId: null);

        Assert.False(holdsParty);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
        tracker.Dispose();
    }

    [Fact]
    public void HoldsPartyOrItsArmy_WhenEngagerKeyIsNull_ReturnsFalse()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);

        Assert.False(tracker.HoldsPartyOrItsArmy(null, "player-party", "member-party", "leader-party"));
        tracker.Dispose();
    }

    [Fact]
    public void HoldsPartyOrItsArmy_WhenEngagerPartyIdIsMissing_ReturnsFalse()
    {
        var tracker = new ConversationPartyTracker(new Mock<IObjectManager>().Object);
        var peer = new object();
        Assert.True(tracker.TryBeginEngagement(peer, null, "member-party", wasAiDisabled: false));

        var holdsParty = tracker.HoldsPartyOrItsArmy(peer, null, "member-party", leaderPartyId: null);

        Assert.False(holdsParty);

        Assert.True(tracker.TryEndEngagement(peer, out _, out _, out _));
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
