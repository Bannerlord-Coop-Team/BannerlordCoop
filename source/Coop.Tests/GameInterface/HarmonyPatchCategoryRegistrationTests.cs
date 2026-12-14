using GameInterface;
using HarmonyLib;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Coop.Tests.GameInterface;

/// <summary>
/// Covers a coop addon patch that fails to apply. It lives in Coop.Tests, the only test assembly without patch classes
/// of its own, because an addon registration applies every uncategorized patch in its assembly.
/// </summary>
public class HarmonyPatchCategoryRegistrationTests
{
    private static bool goodPatchAppliedBeforeFailure;

    [Fact]
    public void ForAddon_APatchFailsToApply_UndoesTheAddonsOtherPatchesWithoutThrowing()
    {
        var coopHarmony = new Harmony($"{nameof(HarmonyPatchCategoryRegistrationTests)}.{Guid.NewGuid()}");

        HarmonyPatchCategoryRegistration.ForAddon(typeof(HarmonyPatchCategoryRegistrationTests).Assembly).Apply(coopHarmony);

        Assert.True(goodPatchAppliedBeforeFailure);
        Assert.False(Harmony.HasAnyPatches("Bannerlord.Coop.Addon.Coop.Tests"));
        Assert.Equal(1, PatchTarget());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int PatchTarget() => 1;

    [HarmonyPatch(typeof(HarmonyPatchCategoryRegistrationTests), nameof(PatchTarget))]
    private static class GoodPatch
    {
        private static void Postfix(ref int __result)
        {
            __result = 2;
        }
    }

    // Fails after GoodPatch applied, so the test sees that patch undone rather than never applied.
    [HarmonyPatch]
    private static class FailingPatch
    {
        private static MethodBase TargetMethod()
        {
            var target = AccessTools.Method(typeof(HarmonyPatchCategoryRegistrationTests), nameof(PatchTarget));
            goodPatchAppliedBeforeFailure = Harmony.GetPatchInfo(target)?.Postfixes.Count == 1;
            throw new InvalidOperationException("Addon patch failed to apply");
        }
    }
}
