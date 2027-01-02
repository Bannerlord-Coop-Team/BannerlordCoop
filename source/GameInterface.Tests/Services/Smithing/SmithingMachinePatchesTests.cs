using Common.Util;
using GameInterface.Services.Smithing.Patches;
using HarmonyLib;
using SandBox.Objects.AnimationPoints;
using SandBox.Objects.Usables;
using System.Collections.Generic;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Xunit;

namespace GameInterface.Tests.Services.Smithing;

/// <summary>Runs the patched vanilla bellows tick without a scene or a skeleton.</summary>
[Collection(nameof(MissionCurrentCollection))]
public sealed class SmithingMachinePatchesTests
{
    private static readonly List<(string Name, int Channel)> Animations = new();

    [Fact]
    public void SmithLeavesPausedBellows_MachineReturnsToIdleAndAcceptsAnvilUser()
    {
        var harmony = new Harmony(nameof(SmithingMachinePatchesTests));
        try
        {
            var skip = new HarmonyMethod(typeof(SmithingMachinePatchesTests), nameof(Skip));
            harmony.Patch(AccessTools.Method(typeof(ScriptComponentBehavior),
                nameof(ScriptComponentBehavior.CacheEditableFieldsForAllScriptComponents)), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(MBAnimation), nameof(MBAnimation.GetActionCodeWithName)), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(UsableMachine), nameof(UsableMachine.OnTick)), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(SynchedMissionObject), nameof(SynchedMissionObject.SetAnimationAtChannelSynched),
                new[] { typeof(string), typeof(int), typeof(float) }),
                prefix: new HarmonyMethod(typeof(SmithingMachinePatchesTests), nameof(RecordAnimation)));
            harmony.CreateClassProcessor(typeof(SmithingMachinePatches)).Patch();

            var machine = ObjectHelper.SkipConstructor<SmithingMachine>();
            machine._machineUsePoint = ObjectHelper.SkipConstructor<AnimationPoint>();
            machine._machineUsePoint._pointRotation = new Vec3(0f, 1f, 0f);
            machine._anvilUsePoint = ObjectHelper.SkipConstructor<AnimationPoint>();
            machine._anvilUsePoint._isDeactivated = true;
            machine._disableTimer = new TaleWorlds.Core.Timer(0f, 9.8f);
            machine._state = SmithingMachine.State.Paused;

            machine.OnTick(0.016f);

            Assert.Equal(SmithingMachine.State.Stable, machine._state);
            Assert.Null(machine._disableTimer);
            Assert.False(machine._anvilUsePoint.IsDeactivated);
            Assert.Equal(("anim_merchant_smithing_machine_idle_with_blend_in", 0), Assert.Single(Animations));

            machine._anvilUsePoint._userAgent = ObjectHelper.SkipConstructor<Agent>();
            machine.OnTick(0.016f);
            Assert.Equal(SmithingMachine.State.UseAnvilPoint, machine._state);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Animations.Clear();
        }
    }

    private static bool Skip() => false;

    private static bool RecordAnimation(string animationName, int channelNo)
    {
        Animations.Add((animationName, channelNo));
        return false;
    }
}
