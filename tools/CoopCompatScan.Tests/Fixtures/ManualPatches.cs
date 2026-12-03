using System.Reflection;
using HarmonyLib;

namespace CoopCompatScan.Tests.Fixtures;

/// <summary>Game declares Update itself.</summary>
internal static class LookupOnNamedType
{
    internal static void Apply(Harmony harmony) => harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.Update)));
}

/// <summary>Game overrides Tick, and the lookup returns the named type's own method.</summary>
internal static class LookupOfOverride
{
    internal static void Apply(Harmony harmony) => harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.Tick)));
}

/// <summary>Game can't see its base type's private members, so Harmony finds them on the base type.</summary>
internal static class LookupThroughBaseType
{
    internal static void Apply(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Game), "Hidden"));
        harmony.Patch(AccessTools.PropertySetter(typeof(Game), "Stash"));
        harmony.Patch(AccessTools.PropertyGetter(typeof(Game), nameof(Game.Speed)));
    }
}

/// <summary>Game and its base type declare Overloaded with different parameters. Harmony settles that with a second
/// lookup the scan doesn't follow.</summary>
internal static class LookupOfOverloadAcrossBaseTypes
{
    internal static void Apply(Harmony harmony) => harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.Overloaded)));
}

/// <summary>A declared lookup never reaches the base type that declares Inherited.</summary>
internal static class DeclaredLookups
{
    internal static void Apply(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.Tick)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.Inherited)));
    }
}

/// <summary>Binding flags could hide Game's own Tick, so only the name one type declares is settled.</summary>
internal static class ReflectionLookups
{
    internal static void Apply(Harmony harmony)
    {
        harmony.Patch(typeof(Game).GetMethod(nameof(Game.Update)));
        harmony.Patch(typeof(Game).GetMethod(nameof(Game.Tick)));
    }
}

/// <summary>Ignoring case, the lookup finds Game's public save and not the base type's private Save.</summary>
internal static class LookupIgnoringCase
{
    internal static void Apply(Harmony harmony) =>
        harmony.Patch(typeof(Game).GetMethod("Save", BindingFlags.IgnoreCase | BindingFlags.Instance | BindingFlags.Public));
}

/// <summary>The getter of an explicitly implemented property is named IScore.get_Score.</summary>
internal static class LookupOfExplicitInterfaceGetter
{
    internal static void Apply(Harmony harmony) =>
        harmony.Patch(AccessTools.PropertyGetter(typeof(Game), "CoopCompatScan.Tests.Fixtures.IScore.Score"));
}

/// <summary>Game has a constructor that takes an int and none that takes a string.</summary>
internal static class ConstructorLookups
{
    internal static void Apply(Harmony harmony)
    {
        harmony.Patch(AccessTools.Constructor(typeof(Game), new[] { typeof(int) }));
        harmony.Patch(AccessTools.Constructor(typeof(Game), new[] { typeof(string) }));
        harmony.Patch(AccessTools.Constructor(typeof(Game), searchForStatic: true));
    }
}

/// <summary>The type is only known where the method is called.</summary>
internal static class LookupOnTypeParameter
{
    internal static void Apply<T>(Harmony harmony) => harmony.Patch(AccessTools.DeclaredMethod(typeof(T), nameof(Game.Update)));
}

/// <summary>Which of the two lookups reaches the call is only known while running.</summary>
internal static class LookupPickedByCondition
{
    internal static void Apply(Harmony harmony, bool reset) =>
        harmony.Patch(reset ? AccessTools.Method(typeof(Game), nameof(Game.Reset)) : AccessTools.Method(typeof(Game), nameof(Game.Update)));
}

/// <summary>Every read of the local sees the one lookup stored in it.</summary>
internal static class LocalStoredOnce
{
    internal static void Apply(Harmony harmony, bool enabled)
    {
        if (!enabled) return;
        var target = AccessTools.Method(typeof(Game), nameof(Game.Update));
        if (target != null) harmony.Patch(target);
    }
}

/// <summary>Which of the two stores the call reads is only known while running.</summary>
internal static class LocalStoredTwice
{
    internal static void Apply(Harmony harmony, bool reset)
    {
        var target = AccessTools.Method(typeof(Game), nameof(Game.Update));
        if (reset) target = AccessTools.Method(typeof(Game), nameof(Game.Reset));
        harmony.Patch(target);
    }
}

/// <summary>An init only setter returns void behind a modifier, which must not shift the values after it.</summary>
internal static class InitOnlySetterBeforePatch
{
    internal static void Apply(Harmony harmony) =>
        harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.Update)), Prefix(new Options { Priority = 1 }));

    private static HarmonyMethod Prefix(Options options) => new(typeof(Game), nameof(Game.Reset)) { priority = options.Priority };

    /// <summary>Holds the init only setter the patch call reads.</summary>
    private sealed class Options
    {
        public int Priority { get; init; }
    }
}
