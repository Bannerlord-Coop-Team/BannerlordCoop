using Missions.Agents.Handlers;
using Xunit;

namespace E2E.Tests.Services.Missions;

/// <summary>Covers the sender's guard snapshot decisions using captured values.</summary>
public class GuardPublicationTests
{
    [Theory]
    [InlineData(0, 0, -1, false, false)]
    [InlineData(0, 1, 0, false, false)]
    public void GuardPublication_ChannelZeroKeepsTheOutgoingTransitionOnItsOwnChannel(
        int heldGuardChannel, int previousAttackChannel, int expectedOmittedChannel,
        bool expectedPublishMountedPose, bool expectedAwaitingMountedPose)
    {
        var previous = new AgentActionHandler.LocalAgentActionState
        {
            Action0WasExplicitlyDiscrete = previousAttackChannel == 0,
            Action1WasExplicitlyDiscrete = previousAttackChannel == 1,
        };
        var publication = AgentActionHandler.GetGuardPublication(
            heldGuardChannel,
            in previous,
            mountedGuard: (Active: false, MatchingPose: false, DirectionChanged: false),
            requiresExplicitSnapshot: false);

        Assert.Equal(expectedOmittedChannel, publication.OmittedGuardChannel);
        Assert.Equal(expectedPublishMountedPose, publication.PublishMountedPose);
        Assert.Equal(expectedAwaitingMountedPose, publication.AwaitingMountedPose);
    }

    [Fact]
    public void GuardPublication_ClearsThePendingPoseWhenMountedGuardEnds()
    {
        var previous = new AgentActionHandler.LocalAgentActionState { AwaitingMountedGuardPose = true };
        var publication = AgentActionHandler.GetGuardPublication(
            heldGuardChannel: -1,
            previous: in previous,
            mountedGuard: (Active: false, MatchingPose: false, DirectionChanged: true),
            requiresExplicitSnapshot: false);

        Assert.Equal(-1, publication.OmittedGuardChannel);
        Assert.False(publication.PublishMountedPose);
        Assert.False(publication.AwaitingMountedPose);
    }
}
