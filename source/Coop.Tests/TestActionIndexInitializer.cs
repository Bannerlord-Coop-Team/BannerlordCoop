using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.MountAndBlade;

namespace Coop.Tests;

/// <summary>
/// Runs the static constructors of <see cref="Agent"/> and <see cref="ActionIndexCache"/> with stubbed action indices.
/// </summary>
/// <remarks>
/// They look up named actions in the native engine, which throws in unit tests and leaves both types unusable for the
/// whole run.
/// </remarks>
internal static class TestActionIndexInitializer
{
    // Clear of the small indices tests make up for their own actions
    private static int nextIndex = 10000;

    [ModuleInitializer]
    public static void Initialize()
    {
        var harmony = new Harmony("coop.tests.action-index");
        harmony.Patch(AccessTools.Method(typeof(MBAnimation), nameof(MBAnimation.GetActionCodeWithName)),
            prefix: new HarmonyMethod(typeof(TestActionIndexInitializer), nameof(UniqueActionCode)));
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(Agent).TypeHandle);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static bool UniqueActionCode(ref int __result)
    {
        __result = nextIndex++;
        return false;
    }
}
