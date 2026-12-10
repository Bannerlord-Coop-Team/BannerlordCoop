using Missions.Messages;
using System;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>Reads and updates a siege ladder's native frame and skeleton on the game thread.</summary>
public interface ISiegeLadderPresentation
{
    SiegeLadderMotion CaptureMotion(SiegeLadder ladder);
    SiegeLadderPose CapturePose(SiegeLadder ladder);
    void InstallPose(SiegeLadder ladder, SiegeLadderPose pose);
    void CorrectMotion(SiegeLadder ladder, SiegeLadderMotion motion);
}

/// <inheritdoc cref="ISiegeLadderPresentation"/>
public class SiegeLadderPresentation : ISiegeLadderPresentation
{
    private const float FrameToleranceSquared = 0.02f * 0.02f;
    private const float ProgressTolerance = 0.03f;

    [Flags]
    internal enum MotionWrites
    {
        // Keep the current frame, clip and progress while refreshing motion metadata and navigation.
        None = 0,
        Frame = 1,
        Clip = 2,
        Progress = 4,
        All = Frame | Clip | Progress,
    }

    public SiegeLadderMotion CaptureMotion(SiegeLadder ladder)
    {
        var skeleton = ladder._ladderSkeleton;
        int clip = skeleton.GetAnimationIndexAtChannel(0);
        return new SiegeLadderMotion(
            clip >= 0 ? skeleton.GetAnimationSpeedAtChannel(0) : -1f,
            clip >= 0 ? skeleton.GetAnimationParameterAtChannel(0) : -1f,
            (int)ladder._animationState, ladder._fallAngularSpeed, ladder._ladderObject.GameEntity.GetGlobalFrame(),
            clip, ladder._lastDotProductOfAnimationAndTargetRotation);
    }

    public SiegeLadderPose CapturePose(SiegeLadder ladder)
        => new(CaptureMotion(ladder), (int)ladder.State, ladder._currentActionAgentCount);

    public void InstallPose(SiegeLadder ladder, SiegeLadderPose pose)
    {
        ladder.State = (SiegeLadder.LadderState)pose.State;
        ladder._currentActionAgentCount = pose.ActionAgentCount;
        ApplyMotion(ladder, pose.Motion, MotionWrites.All);
    }

    public void CorrectMotion(SiegeLadder ladder, SiegeLadderMotion motion)
    {
        var local = CaptureMotion(ladder);
        int clip = local.AnimationIndex;
        bool landed = local.AnimationState == (int)SiegeLadder.LadderAnimationState.Static && clip >= 0
            && (clip == ladder._trembleGroundAnimationIndex || clip == ladder._trembleWallLightAnimationIndex
                || clip == ladder._trembleWallHeavyAnimationIndex);

        var correction = GetCorrection(local, motion, landed);
        if (correction is { } write)
            ApplyMotion(ladder, motion, write);
    }

    internal static MotionWrites? GetCorrection(SiegeLadderMotion local, SiegeLadderMotion motion, bool landed)
    {
        // A replica can finish the fall before the simulator's landing transition arrives.
        if (landed && motion.AnimationState != (int)SiegeLadder.LadderAnimationState.Static) return null;

        var writes = MotionWrites.None;
        if (local.AnimationState != motion.AnimationState || !FramesMatch(local.Frame, motion.Frame))
            writes |= MotionWrites.Frame;

        bool setClip = local.AnimationIndex != motion.AnimationIndex;
        if (setClip) writes |= MotionWrites.Clip;

        float progressError = motion.AnimationProgress - local.AnimationProgress;
        bool canAdjustProgress = !landed || progressError > 0f;
        bool setProgress = setClip || (canAdjustProgress && Math.Abs(progressError) >= ProgressTolerance);
        if (setProgress) writes |= MotionWrites.Progress;
        return writes;
    }

    private static bool FramesMatch(MatrixFrame left, MatrixFrame right)
        => (left.origin - right.origin).LengthSquared < FrameToleranceSquared
            && (left.rotation.s - right.rotation.s).LengthSquared < FrameToleranceSquared
            && (left.rotation.f - right.rotation.f).LengthSquared < FrameToleranceSquared
            && (left.rotation.u - right.rotation.u).LengthSquared < FrameToleranceSquared;

    private static void ApplyMotion(SiegeLadder ladder, SiegeLadderMotion motion, MotionWrites writes)
    {
        bool setFrame = (writes & MotionWrites.Frame) != 0;
        var mode = (SiegeLadder.LadderAnimationState)motion.AnimationState;
        ladder._animationState = mode;
        if (setFrame || mode == SiegeLadder.LadderAnimationState.PhysicallyDynamic)
            ladder._fallAngularSpeed = motion.FallAngularSpeed;

        if (setFrame)
        {
            ladder._lastDotProductOfAnimationAndTargetRotation = motion.LastTargetDotProduct;
            var frame = motion.Frame;
            frame.rotation.Orthonormalize();
            ladder._ladderObject.GameEntity.SetGlobalFrame(frame);
            if (mode == SiegeLadder.LadderAnimationState.PhysicallyDynamic)
            {
                // OnTick raising and OnLadderStateChange's stopped push-back both fall toward the wall.
                bool toWall = ladder.State is SiegeLadder.LadderState.BeingRaised
                    or SiegeLadder.LadderState.BeingRaisedStartFromGround or SiegeLadder.LadderState.BeingPushedBackStopped;
                var target = toWall ? ladder._ladderUpFrame.origin : ladder._ladderDownFrame.origin;
                ladder._ladderObject.SetLocalPositionSmoothStep(ref target);
            }
        }

        var skeleton = ladder._ladderSkeleton;
        if ((writes & MotionWrites.Clip) != 0) skeleton.SetAnimationAtChannel(motion.AnimationIndex, 0);
        if (motion.AnimationIndex >= 0)
        {
            skeleton.SetAnimationSpeedAtChannel(0, motion.AnimationSpeed);
            if ((writes & MotionWrites.Progress) != 0)
                skeleton.SetAnimationParameterAtChannel(0, MBMath.ClampFloat(motion.AnimationProgress, 0f, 1f));
            if ((writes & (MotionWrites.Frame | MotionWrites.Progress)) != 0)
                skeleton.ForceUpdateBoneFrames();
        }
        ladder.CalculateNavigationAndPhysics();
    }
}
