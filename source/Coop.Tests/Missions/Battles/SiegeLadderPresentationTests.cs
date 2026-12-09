using Missions.Battles;
using Missions.Messages;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace Coop.Tests.Missions.Battles;

/// <summary>Covers the replica's correction decisions for ladder motion.</summary>
public class SiegeLadderPresentationTests
{
    [Theory]
    [InlineData(false, false, 0.51f, false, false)]
    [InlineData(false, false, 0.55f, false, true)]
    [InlineData(true, false, 0.45f, false, false)]
    [InlineData(true, false, 0.55f, false, true)]
    [InlineData(true, true, 0.55f, true, false)]
    public void LadderMotion_LeavesLandingInPlaceAndOnlyCorrectsMeaningfulDrift(
        bool landed, bool incomingFall, float progress, bool skip, bool correctProgress)
    {
        var mode = landed ? SiegeLadder.LadderAnimationState.Static : SiegeLadder.LadderAnimationState.Animated;
        var local = new SiegeLadderMotion(1f, 0.5f, (int)mode, 0f, MatrixFrame.Identity, 17, 0.96f);
        var motion = local with
        {
            AnimationProgress = progress,
            AnimationState = incomingFall ? (int)SiegeLadder.LadderAnimationState.PhysicallyDynamic : local.AnimationState,
        };

        var correction = SiegeLadderPresentation.GetCorrection(local, motion, landed);

        if (skip) Assert.Null(correction);
        else Assert.Equal((false, false, correctProgress), correction!.Value);
    }
}
