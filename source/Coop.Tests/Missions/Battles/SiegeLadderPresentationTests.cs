using Missions.Battles;
using Missions.Messages;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;
using MotionWrites = Missions.Battles.SiegeLadderPresentation.MotionWrites;

namespace Coop.Tests.Missions.Battles;

/// <summary>Covers the replica's correction decisions for ladder motion.</summary>
public class SiegeLadderPresentationTests
{
    [Theory]
    [InlineData(false, false, false, 0.51f, (int)MotionWrites.None)]
    [InlineData(false, false, false, 0.55f, (int)MotionWrites.Progress)]
    [InlineData(false, false, false, 0.45f, (int)MotionWrites.Progress)]
    [InlineData(false, true, false, 0.50f, (int)MotionWrites.Frame)]
    [InlineData(false, false, true, 0.50f, (int)(MotionWrites.Clip | MotionWrites.Progress))]
    [InlineData(true, false, false, 0.45f, (int)MotionWrites.None)]
    [InlineData(true, false, false, 0.55f, (int)MotionWrites.Progress)]
    [InlineData(true, true, false, 0.55f, null)]
    public void LadderMotion_LeavesLandingInPlaceAndOnlyCorrectsMeaningfulDrift(
        bool landed, bool incomingFall, bool clipChanged, float progress, int? expectedWrites)
    {
        var mode = landed ? SiegeLadder.LadderAnimationState.Static : SiegeLadder.LadderAnimationState.Animated;
        var local = new SiegeLadderMotion(1f, 0.5f, (int)mode, 0f, MatrixFrame.Identity, 17, 0.96f);
        var motion = local with
        {
            AnimationProgress = progress,
            AnimationState = incomingFall ? (int)SiegeLadder.LadderAnimationState.PhysicallyDynamic : local.AnimationState,
            AnimationIndex = clipChanged ? 18 : local.AnimationIndex,
        };

        var correction = SiegeLadderPresentation.GetCorrection(local, motion, landed);

        Assert.Equal((MotionWrites?)expectedWrites, correction);
    }
}
