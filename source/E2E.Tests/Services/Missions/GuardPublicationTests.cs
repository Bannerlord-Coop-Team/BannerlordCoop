using Missions.Agents.Handlers;
using Xunit;

namespace E2E.Tests.Services.Missions;

/// <summary>Covers the sender's guard snapshot decisions using captured values.</summary>
public class GuardPublicationTests
{
    public static IEnumerable<object[]> GuardPublicationCases()
    {
        yield return Case(heldGuardChannel: 0, expectedOmittedChannel: 0);
        yield return Case(expectedOmittedChannel: 1);
        yield return Case(requiresExplicitSnapshot: true);
        yield return Case(previous: (SentReaction: true, AwaitingPose: false, HadNonDefendingSnapshot: false));
        yield return Case(previous: (SentReaction: false, AwaitingPose: false, HadNonDefendingSnapshot: true));
        yield return Case(heldGuardChannel: -1, mountedGuard: (Active: true, MatchingPose: true, DirectionChanged: true));
        yield return Case(heldGuardChannel: -1, mountedGuard: (Active: true, MatchingPose: false, DirectionChanged: true),
            expectedAwaitingPose: true);
        yield return Case(heldGuardChannel: -1, previous: (SentReaction: false, AwaitingPose: true, HadNonDefendingSnapshot: false),
            mountedGuard: (Active: true, MatchingPose: false, DirectionChanged: false), expectedAwaitingPose: true);
        yield return Case(previous: (SentReaction: false, AwaitingPose: true, HadNonDefendingSnapshot: false),
            mountedGuard: (Active: true, MatchingPose: true, DirectionChanged: false), expectedPublishPose: true);
        yield return Case(heldGuardChannel: -1, previous: (SentReaction: false, AwaitingPose: true, HadNonDefendingSnapshot: false));
    }

    [Theory]
    [MemberData(nameof(GuardPublicationCases))]
    public void GuardPublication_UsesInputUntilAnExplicitPoseIsNeeded(
        int heldGuardChannel, bool sentReaction, bool awaitingPose, bool hadNonDefendingSnapshot,
        bool mountedGuardActive, bool matchingMountedPose, bool directionChanged, bool requiresExplicitSnapshot,
        int expectedOmittedChannel, bool expectedPublishPose, bool expectedAwaitingPose)
    {
        var result = AgentActionHandler.GetGuardPublication(
            heldGuardChannel,
            (sentReaction, awaitingPose, hadNonDefendingSnapshot),
            (mountedGuardActive, matchingMountedPose, directionChanged),
            requiresExplicitSnapshot);

        Assert.Equal((expectedOmittedChannel, expectedPublishPose, expectedAwaitingPose), result);
    }

    private static object[] Case(
        int heldGuardChannel = 1,
        (bool SentReaction, bool AwaitingPose, bool HadNonDefendingSnapshot) previous = default,
        (bool Active, bool MatchingPose, bool DirectionChanged) mountedGuard = default,
        bool requiresExplicitSnapshot = false,
        int expectedOmittedChannel = -1,
        bool expectedPublishPose = false,
        bool expectedAwaitingPose = false) =>
        new object[]
        {
            heldGuardChannel, previous.SentReaction, previous.AwaitingPose, previous.HadNonDefendingSnapshot,
            mountedGuard.Active, mountedGuard.MatchingPose, mountedGuard.DirectionChanged, requiresExplicitSnapshot,
            expectedOmittedChannel, expectedPublishPose, expectedAwaitingPose,
        };
}
