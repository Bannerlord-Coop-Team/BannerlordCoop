using HarmonyLib;
using System.Reflection;

namespace E2E.Tests.Util;

/// <summary>
/// Makes each given method throw until disposed. Open it inside a server call, whose game lock keeps other tests out.
/// </summary>
internal sealed class ThrowingMethodsScope : IDisposable
{
    private static object? throwingTarget;

    private bool ownsThrowingTarget;
    private readonly Harmony harmony = new($"throwing-methods.{Guid.NewGuid():N}");

    public ThrowingMethodsScope(params MethodBase[] methods)
    {
        foreach (var method in methods)
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(ThrowingMethodsScope), nameof(Throw)));
    }

    // Also thrown from listeners a test adds, so every stubbed failure is the same exception
    public static bool Throw() => throw new InvalidOperationException("Stubbed failure");

    public static ThrowingMethodsScope After(MethodBase method)
    {
        var scope = new ThrowingMethodsScope();
        scope.harmony.Patch(method, postfix: new HarmonyMethod(typeof(ThrowingMethodsScope), nameof(ThrowAfterCall)));
        return scope;
    }

    /// <summary>The method throws only when it is called on, or with, the target. One such scope can be open at a time.</summary>
    public static ThrowingMethodsScope OnlyFor(object target, MethodBase method)
    {
        throwingTarget = target;
        var scope = new ThrowingMethodsScope { ownsThrowingTarget = true };
        scope.harmony.Patch(method,
            prefix: new HarmonyMethod(typeof(ThrowingMethodsScope), nameof(ThrowForTarget)) { priority = Priority.First });
        return scope;
    }

    public void Dispose()
    {
        harmony.UnpatchAll(harmony.Id);
        if (ownsThrowingTarget) throwingTarget = null;
    }

    private static void ThrowAfterCall() => Throw();

    private static void ThrowForTarget(object __instance, object[] __args)
    {
        if (__args.Append(__instance).Any(value => ReferenceEquals(value, throwingTarget))) Throw();
    }
}
