using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Environment.MockEngine;

/// <summary>
/// Runs the static constructor of <see cref="Agent"/> with the fixture's action indices when this assembly loads.
/// </summary>
internal static class AgentStaticConstructorInitializer
{
    // It looks up named actions in the native engine, and a throw there breaks Agent for the whole test process.
    [ModuleInitializer]
    public static void Initialize()
    {
        var harmony = new Harmony("e2e.tests.agent-static-constructor");
        harmony.Patch(AccessTools.Method(typeof(MBAnimation), nameof(MBAnimation.GetActionCodeWithName)),
            prefix: new HarmonyMethod(typeof(MissionEngineFixture), nameof(MissionEngineFixture.MBAnimation_GetActionCodeWithName)));
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(Agent).TypeHandle);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }
}
