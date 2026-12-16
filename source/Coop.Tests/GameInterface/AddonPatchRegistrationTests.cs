using GameInterface;
using GameInterface.AutoSync;
using GameInterface.Services.Addons;
using HarmonyLib;
using Moq;
using System;
using System.Collections.Generic;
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
    private const string PatchFailure = "Addon patch failed to apply";

    private static bool goodPatchAppliedBeforeFailure;
    private static bool throwWhenRemoving;
    private static bool otherModsTranspilerThrows;
    private static bool removingThrew;
    private static int patchAttempts;

    [Fact]
    public void Apply_APatchFailsToApply_UndoesTheAddonsOtherPatchesWithoutThrowing()
    {
        var registration = CreateRegistration(new Dictionary<Assembly, IReadOnlyList<string>>(), out var loadedAddons);

        registration.Apply();

        AssertSkipped(loadedAddons, PatchFailure);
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
        var registration = CreateRegistration(new Dictionary<Assembly, IReadOnlyList<string>>(), out var loadedAddons);

        try
        {
            throwWhenRemoving = true;
            registration.Apply();

            AssertSkipped(loadedAddons, PatchFailure, "could not be removed");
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
    public void PatchAll_OnReconnect_ListsTheFailedPatchesWithoutTryingThemAgain()
    {
        var failures = new Dictionary<Assembly, IReadOnlyList<string>>();
        CreateRegistration(failures, out _).Apply();
        patchAttempts = 0;

        var harmony = new Harmony("AddonPatchRegistrationTests.Coop");
        harmony.Patch(
            AccessTools.Method(typeof(AddonPatchRegistrationTests), nameof(PatchTarget)),
            prefix: new HarmonyMethod(typeof(AddonPatchRegistrationTests), nameof(CoopPrefix)));

        try
        {
            new global::GameInterface.GameInterface(
                harmony,
                Mock.Of<IAutoSyncPatchCollector>(),
                Mock.Of<IAutoSyncPatcher>(),
                Mock.Of<IGameInterfacePatchInstaller>(),
                Array.Empty<HarmonyPatchCategoryRegistration>(),
                new[] { CreateRegistration(failures, out var loadedAddons) }).PatchAll();

            AssertSkipped(loadedAddons, PatchFailure);
            Assert.Equal(0, patchAttempts);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void CoopPrefix()
    {
    }

    // Each registration stands for a session, which has its own list and shares the earlier sessions' failures.
    private static AddonPatchRegistration CreateRegistration(
        IDictionary<Assembly, IReadOnlyList<string>> failures, out LoadedCoopAddons loadedAddons)
    {
        loadedAddons = new LoadedCoopAddons(Array.Empty<(string, string)>());
        return new AddonPatchRegistration(typeof(AddonPatchRegistrationTests).Assembly, loadedAddons, failures);
    }

    private static void AssertSkipped(LoadedCoopAddons loadedAddons, params string[] reasons)
    {
        Assert.Equal(reasons.Length, loadedAddons.Skipped.Count);
        for (int i = 0; i < reasons.Length; i++)
        {
            Assert.Equal("Coop.Tests.dll", loadedAddons.Skipped[i].File);
            Assert.Contains(reasons[i], loadedAddons.Skipped[i].Reason);
        }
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
            patchAttempts++;
            var target = AccessTools.Method(typeof(AddonPatchRegistrationTests), nameof(PatchTarget));
            goodPatchAppliedBeforeFailure = Harmony.GetPatchInfo(target)?.Postfixes.Count == 1;
            // Only from here on, so GoodPatch applies and its removal fails.
            otherModsTranspilerThrows = throwWhenRemoving;
            throw new InvalidOperationException(PatchFailure);
        }
    }
}
