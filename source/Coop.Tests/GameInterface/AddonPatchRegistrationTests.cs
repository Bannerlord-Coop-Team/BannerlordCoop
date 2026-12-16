using GameInterface;
using GameInterface.AutoSync;
using GameInterface.Services.Addons;
using HarmonyLib;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace Coop.Tests.GameInterface;

/// <summary>
/// Covers a coop addon patch that fails to apply. It lives in Coop.Tests, the only test assembly without patch classes
/// of its own, because an addon registration applies every uncategorized patch in its assembly.
/// </summary>
public class AddonPatchRegistrationTests
{
    private const string AddonHarmonyId = "Bannerlord.Coop.Addon.Coop.Tests";

    private static bool goodPatchAppliedBeforeFailure;
    private static bool throwWhenRemoving;
    private static bool otherModsTranspilerThrows;
    private static bool removingThrew;

    [Fact]
    public void Apply_APatchFailsToApply_UndoesTheAddonsOtherPatchesWithoutThrowing()
    {
        AssertListedAsSkipped(registration => registration.Apply());

        Assert.True(goodPatchAppliedBeforeFailure);
        Assert.False(Harmony.HasAnyPatches(AddonHarmonyId));
        Assert.Equal(1, PatchTarget());
    }

    // Removing the addon's patches rebuilds the method, which runs the other mod's transpiler again.
    [Fact]
    public void Apply_RemovingThePatchesFailsToo_StillListsThePatchThatFailed()
    {
        var otherMod = new Harmony("AddonPatchRegistrationTests.OtherMod");
        otherMod.Patch(
            AccessTools.Method(typeof(AddonPatchRegistrationTests), nameof(PatchTarget)),
            transpiler: new HarmonyMethod(typeof(AddonPatchRegistrationTests), nameof(OtherModsTranspiler)));

        try
        {
            throwWhenRemoving = true;
            AssertListedAsSkipped(registration => registration.Apply(), "could not be removed");
            Assert.True(removingThrew);
        }
        finally
        {
            throwWhenRemoving = false;
            otherModsTranspilerThrows = false;
            removingThrew = false;
            otherMod.UnpatchAll(AddonHarmonyId);
            otherMod.UnpatchAll(otherMod.Id);
        }
    }

    // Co-op's own patches are still applied then, and each session has its own list.
    [Fact]
    public void PatchAll_OnReconnect_ListsTheFailedPatchesAgain()
    {
        var harmony = new Harmony("AddonPatchRegistrationTests.Coop");
        harmony.Patch(
            AccessTools.Method(typeof(AddonPatchRegistrationTests), nameof(PatchTarget)),
            prefix: new HarmonyMethod(typeof(AddonPatchRegistrationTests), nameof(CoopPrefix)));

        try
        {
            AssertListedAsSkipped(registration => new global::GameInterface.GameInterface(
                harmony,
                Mock.Of<IAutoSyncPatchCollector>(),
                Mock.Of<IAutoSyncPatcher>(),
                Mock.Of<IGameInterfacePatchInstaller>(),
                Array.Empty<HarmonyPatchCategoryRegistration>(),
                new[] { registration }).PatchAll());
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void CoopPrefix()
    {
    }

    private static void AssertListedAsSkipped(Action<AddonPatchRegistration> apply, params string[] alsoListed)
    {
        var loadedAddons = new LoadedCoopAddons(Array.Empty<string>(), Array.Empty<(string, string)>());

        apply(new AddonPatchRegistration(typeof(AddonPatchRegistrationTests).Assembly, loadedAddons));

        Assert.All(loadedAddons.Skipped, skip => Assert.Equal("Coop.Tests.dll", skip.File));
        Assert.Collection(loadedAddons.Skipped, alsoListed.Prepend("Addon patch failed to apply")
            .Select(reason => new Action<(string File, string Reason)>(skip => Assert.Contains(reason, skip.Reason))).ToArray());
    }

    private static IEnumerable<CodeInstruction> OtherModsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        if (!otherModsTranspilerThrows) return instructions;

        removingThrew = true;
        throw new InvalidOperationException("Another mod's transpiler failed");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int PatchTarget() => 1;

    [HarmonyPatch(typeof(AddonPatchRegistrationTests), nameof(PatchTarget))]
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
            var target = AccessTools.Method(typeof(AddonPatchRegistrationTests), nameof(PatchTarget));
            goodPatchAppliedBeforeFailure = Harmony.GetPatchInfo(target)?.Postfixes.Count == 1;
            // Only from here on, so GoodPatch applies and its removal fails.
            otherModsTranspilerThrows = throwWhenRemoving;
            throw new InvalidOperationException("Addon patch failed to apply");
        }
    }
}
