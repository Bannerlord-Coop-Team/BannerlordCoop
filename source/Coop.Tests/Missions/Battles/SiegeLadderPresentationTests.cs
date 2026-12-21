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
        var local = new SiegeLadderMotion(1f, 0.5f, (int)mode, 0f, MatrixFrame.Identity, 17, 0.96f, Vec3.Zero);
        var motion = local with
        {
            AnimationProgress = progress,
            AnimationState = incomingFall ? (int)SiegeLadder.LadderAnimationState.PhysicallyDynamic : local.AnimationState,
            AnimationIndex = clipChanged ? 18 : local.AnimationIndex,
        };

        var correction = SiegeLadderPresentation.GetCorrection(local, motion, landed);

        Assert.Equal((MotionWrites?)expectedWrites, correction);
    }

    [Theory]
    [InlineData(0.01f, false, (int)MotionWrites.None)]
    [InlineData(0.05f, false, (int)MotionWrites.Frame)]
    [InlineData(0.01f, true, (int)MotionWrites.Target)]
    public void LadderMotion_CorrectsFrameDriftAndStaleFallTargets(float frameOffset, bool targetChanged, int expectedWrites)
    {
        var local = new SiegeLadderMotion(1f, 0.5f, (int)SiegeLadder.LadderAnimationState.PhysicallyDynamic, -0.53f,
            MatrixFrame.Identity, 17, 0.96f, new Vec3(-2f, 0.5f, 4f));
        var motion = local with
        {
            Frame = new MatrixFrame(Mat3.Identity, new Vec3(frameOffset, 0f, 0f)),
            LocalSmoothStepTarget = targetChanged ? new Vec3(2f, 0.5f, 4f) : local.LocalSmoothStepTarget,
        };

        Assert.Equal((MotionWrites?)expectedWrites, SiegeLadderPresentation.GetCorrection(local, motion, landed: false));
    }

    [Theory]
    [InlineData((int)SiegeLadder.LadderAnimationState.Static, 17, 17, true)]
    [InlineData((int)SiegeLadder.LadderAnimationState.Static, 18, 17, true)]
    [InlineData((int)SiegeLadder.LadderAnimationState.Static, 19, 17, true)]
    [InlineData((int)SiegeLadder.LadderAnimationState.Static, 20, 17, false)]
    [InlineData((int)SiegeLadder.LadderAnimationState.Static, -1, -1, false)]
    [InlineData((int)SiegeLadder.LadderAnimationState.PhysicallyDynamic, 17, 17, false)]
    public void LadderMotion_RecognizesOnlyStaticLandingClips(int mode, int clip, int groundClip, bool landed)
    {
        var motion = new SiegeLadderMotion(1f, 0.5f, mode, 0f, MatrixFrame.Identity, clip, 0.96f, Vec3.Zero);

        Assert.Equal(landed, SiegeLadderPresentation.HasLanded(motion, groundClip, wallLightClip: 18, wallHeavyClip: 19));
    }
}
