using System.Reflection;
using HarmonyLib;

namespace CoopCompatScan.Tests.Fixtures;

/// <summary>TargetMethod names the one method the class patches.</summary>
[HarmonyPatch]
internal static class SingleTargetProvider
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(Game), nameof(Game.Reset));

    private static void Prefix() { }
}

/// <summary>TargetMethods names each method the class patches.</summary>
[HarmonyPatch]
internal static class ArrayProvider
{
    private static IEnumerable<MethodBase> TargetMethods() => new MethodBase[]
    {
        AccessTools.Method(typeof(Game), nameof(Game.Update)),
        AccessTools.Method(typeof(Game), nameof(Game.Reset)),
    };

    private static void Prefix() { }
}

/// <summary>The name in the loop is only known while running, so that yield stays open.</summary>
[HarmonyPatch]
internal static class IteratorProvider
{
    private static readonly string[] Names = { nameof(Game.Reset) };

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Game), nameof(Game.Update));
        foreach (var name in Names)
            yield return AccessTools.Method(typeof(Game), name);
    }

    private static void Prefix() { }
}

/// <summary>Without a second argument the lookup returns the instance and the static constructors.</summary>
[HarmonyPatch]
internal static class ConstructorsProvider
{
    private static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredConstructors(typeof(Game));

    private static void Prefix() { }
}

/// <summary>False leaves the static constructor out.</summary>
[HarmonyPatch]
internal static class InstanceConstructorsProvider
{
    private static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredConstructors(typeof(Game), searchForStatic: false);

    private static void Prefix() { }
}

/// <summary>Which constructors the lookup returns is only known while running.</summary>
[HarmonyPatch]
internal static class ConstructorsPickedWhileRunning
{
    internal static bool IsStatic { get; set; }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        bool? searchForStatic = null;
        if (IsStatic) searchForStatic = true;
        return AccessTools.GetDeclaredConstructors(typeof(Game), searchForStatic);
    }

    private static void Prefix() { }
}

/// <summary>Harmony refuses a class that gives targets in bulk and also names a member.</summary>
[HarmonyPatch(nameof(Game.Update))]
internal static class ProviderNextToNamedMember
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(Game), nameof(Game.Reset));

    private static void Prefix() { }
}

/// <summary>[HarmonyPatchAll] patches every member of Game and never asks the provider.</summary>
[HarmonyPatch(typeof(Game))]
[HarmonyPatchAll]
internal static class WholeTypeNextToProvider
{
    private static MethodBase TargetMethod() => AccessTools.Method(typeof(Game), nameof(Game.Reset));

    private static void Prefix() { }
}

/// <summary>Which of the two stores runs last is only known while running.</summary>
[HarmonyPatch]
internal static class ArrayElementStoredTwice
{
    internal static bool IsLate { get; set; }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        var targets = new MethodBase[] { AccessTools.Method(typeof(Game), nameof(Game.Update)) };
        if (IsLate) targets[0] = AccessTools.Method(typeof(Game), nameof(Game.Reset));
        return targets;
    }

    private static void Prefix() { }
}

/// <summary>The call that receives the array replaces what is in it.</summary>
[HarmonyPatch]
internal static class ArrayHandedToACall
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var targets = new MethodBase[] { AccessTools.Method(typeof(Game), nameof(Game.Update)) };
        Array.Fill(targets, AccessTools.Method(typeof(Game), nameof(Game.Reset)));
        return targets;
    }

    private static void Prefix() { }
}
