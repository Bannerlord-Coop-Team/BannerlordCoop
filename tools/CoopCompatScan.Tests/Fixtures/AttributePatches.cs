using HarmonyLib;

namespace CoopCompatScan.Tests.Fixtures;

/// <summary>The method's attribute adds the name to the type on the class.</summary>
[HarmonyPatch(typeof(Game))]
internal static class TypeOnClassNameOnMethod
{
    [HarmonyPatch(nameof(Game.Update))]
    private static void Prefix() { }
}

/// <summary>Each patch method is a patch site of its own.</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Update))]
internal static class PrefixAndPostfix
{
    private static void Prefix() { }

    private static void Postfix() { }
}

/// <summary>The MethodType picks the property's setter.</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Speed), MethodType.Setter)]
internal static class SetterByMethodType
{
    private static void Postfix() { }
}

/// <summary>A constructor needs no member name.</summary>
[HarmonyPatch(typeof(Game), MethodType.Constructor)]
internal static class ConstructorByMethodType
{
    private static void Postfix() { }
}

/// <summary>Harmony patches the enumerator's MoveNext here, in a class the compiler names.</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Update), MethodType.Enumerator)]
internal static class EnumeratorByMethodType
{
    private static void Postfix() { }
}

/// <summary>Harmony finds a type named in a string while running, and it replaces the type on the class.</summary>
[HarmonyPatch(typeof(Game))]
internal static class TypeNamedInString
{
    [HarmonyPatch("CoopCompatScan.Tests.Fixtures.GameBase", nameof(GameBase.Inherited))]
    private static void Prefix() { }
}

/// <summary>An array type has no Update of its own, so the attribute names no method of Game.</summary>
[HarmonyPatch(typeof(Game[]), nameof(Game.Update))]
internal static class TypeIsAnArray
{
    private static void Prefix() { }
}

/// <summary>The method's array type replaces the type on the class, and an array type has no Update.</summary>
[HarmonyPatch(typeof(Game))]
internal static class MethodTypeIsAnArray
{
    [HarmonyPatch(typeof(Game[]), nameof(Game.Update))]
    private static void Prefix() { }
}

/// <summary>PatchAll processes a class that carries any Harmony attribute, not only HarmonyPatch.</summary>
[HarmonyPatchCategory("late")]
internal static class MarkedByCategoryOnly
{
    [HarmonyPatch(typeof(Game), nameof(Game.Reset))]
    [HarmonyPostfix]
    private static void AfterReset() { }
}

/// <summary>A mod's own attribute derived from HarmonyPatch, which names the target in its constructor.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class UpdatePatchAttribute : HarmonyPatch
{
    public UpdatePatchAttribute() : base(typeof(Game), nameof(Game.Update)) { }
}

/// <summary>Harmony reads the target from the derived attribute's constructor, which the scan doesn't run.</summary>
[UpdatePatch]
internal static class MarkedByCustomAttribute
{
    private static void Prefix() { }
}

/// <summary>PatchAll skips a class without a Harmony attribute of its own.</summary>
internal static class UnmarkedClass
{
    [HarmonyPatch(typeof(Game), nameof(Game.Update))]
    private static void Prefix() { }
}

/// <summary>A reverse patch copies the original and leaves it undetoured.</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Update))]
internal static class ReversePatchOnly
{
    [HarmonyReversePatch]
    private static void CallOriginal(Game game) { }
}

/// <summary>A class without a patch method patches nothing.</summary>
[HarmonyPatch(typeof(Game), nameof(Game.Update))]
internal class WithoutPatchMethods
{
    private static void Helper() { }
}

/// <summary>Harmony reads the base class's attributes after the class's own, so Update replaces Reset.</summary>
[HarmonyPatch(nameof(Game.Reset))]
internal sealed class TargetFromBaseClass : WithoutPatchMethods
{
    private static void Postfix() { }
}
