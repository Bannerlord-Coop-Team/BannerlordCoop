using HarmonyLib;
using System.Runtime.CompilerServices;
using TaleWorlds.MountAndBlade;

namespace E2E.Tests.Environment.MockEngine;

/// <summary>
/// Runs the static constructors of <see cref="Agent"/> and <see cref="ActionIndexCache"/> with the fixture's action
/// indices when this assembly loads.
/// </summary>
internal static class AgentStaticConstructorInitializer
{
    // Both call the native engine. If a test uses Agent before MissionEngineFixture stubs that call, the throw breaks
    // Agent for the whole test process.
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
