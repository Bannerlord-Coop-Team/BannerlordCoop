using Missions.Messages;
using System;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace Missions.Battles;

/// <summary>[Game thread] Captures and installs a siege ladder's state, user count, frame and skeleton motion.</summary>
public interface ISiegeLadderPresentation
{
    SiegeLadderMotion CaptureMotion(SiegeLadder ladder);
    SiegeLadderPose CapturePose(SiegeLadder ladder);

    /// <summary>[Game thread, with capture suppressed] Installs a complete pose for a join or handoff.</summary>
    void InstallPose(SiegeLadder ladder, SiegeLadderPose pose);

    /// <summary>[Game thread, with capture suppressed] Corrects the motion of a ladder that advances locally.</summary>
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
        // Keep the current frame, clip, progress and target while refreshing motion metadata and navigation.
        None = 0,
        Frame = 1,
        Clip = 2,
        Progress = 4,
        Target = 8,
        All = Frame | Clip | Progress | Target,
    }

    public SiegeLadderMotion CaptureMotion(SiegeLadder ladder)
    {
        var skeleton = ladder._ladderSkeleton;
        int clip = skeleton.GetAnimationIndexAtChannel(0);
        bool hasClip = clip >= 0;
        return new SiegeLadderMotion(
            AnimationSpeed: hasClip ? skeleton.GetAnimationSpeedAtChannel(0) : -1f,
            AnimationProgress: hasClip ? skeleton.GetAnimationParameterAtChannel(0) : -1f,
            AnimationState: (int)ladder._animationState,
            FallAngularSpeed: ladder._fallAngularSpeed,
            Frame: ladder._ladderObject.GameEntity.GetGlobalFrame(),
            AnimationIndex: clip,
            LastTargetDotProduct: ladder._lastDotProductOfAnimationAndTargetRotation,
            LocalSmoothStepTarget: ladder._ladderObject._lastSynchedFrame.origin);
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
        bool landed = HasLanded(local, ladder._trembleGroundAnimationIndex,
            ladder._trembleWallLightAnimationIndex, ladder._trembleWallHeavyAnimationIndex);

        var correction = GetCorrection(local, motion, landed);
        if (correction is { } write)
            ApplyMotion(ladder, motion, write);
    }

    internal static bool HasLanded(SiegeLadderMotion local, int groundClip, int wallLightClip, int wallHeavyClip)
    {
        int clip = local.AnimationIndex;
        return local.AnimationState == (int)SiegeLadder.LadderAnimationState.Static && clip >= 0
            && (clip == groundClip || clip == wallLightClip || clip == wallHeavyClip);
    }

    internal static MotionWrites? GetCorrection(SiegeLadderMotion local, SiegeLadderMotion motion, bool landed)
    {
        // A replica can finish the fall before the simulator's landing transition arrives.
        if (landed && motion.AnimationState != (int)SiegeLadder.LadderAnimationState.Static) return null;

        var writes = MotionWrites.None;
        if (local.AnimationState != motion.AnimationState || !FramesMatch(local.Frame, motion.Frame))
            writes |= MotionWrites.Frame;

        if (motion.AnimationState == (int)SiegeLadder.LadderAnimationState.PhysicallyDynamic
            && local.LocalSmoothStepTarget != motion.LocalSmoothStepTarget)
            writes |= MotionWrites.Target;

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
        bool falling = mode == SiegeLadder.LadderAnimationState.PhysicallyDynamic;
        ladder._animationState = mode;
        // A falling ladder follows the simulator's angular speed even while its frame is within tolerance.
        if (setFrame || falling)
            ladder._fallAngularSpeed = motion.FallAngularSpeed;

        if (setFrame)
        {
            ladder._lastDotProductOfAnimationAndTargetRotation = motion.LastTargetDotProduct;
            var frame = motion.Frame;
            frame.rotation.Orthonormalize();
            ladder._ladderObject.GameEntity.SetGlobalFrame(frame);
        }

        // Re-arm the smooth step after a snap in case the object already reached the same target.
        if (falling && (setFrame || (writes & MotionWrites.Target) != 0))
        {
            var target = motion.LocalSmoothStepTarget;
            ladder._ladderObject.SetLocalPositionSmoothStep(ref target);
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
