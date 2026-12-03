namespace CoopCompatScan;

/// <summary>The kind of member a patch or a lookup names, numbered as Harmony's MethodType.</summary>
internal enum MemberKind
{
    Method = 0,
    Getter = 1,
    Setter = 2,
    Constructor = 3,
    StaticConstructor = 4,
}

/// <summary>The Harmony names and naming rules the scan reads patches by.</summary>
internal static class HarmonyNames
{
    internal const string AssemblyName = "0Harmony";
    internal const string Harmony = "HarmonyLib.Harmony";
    internal const string AccessTools = "HarmonyLib.AccessTools";
    internal const string PatchAttribute = "HarmonyLib.HarmonyPatch";
    internal const string MethodType = "HarmonyLib.MethodType";
    internal const string PatchAllAttribute = "HarmonyLib.HarmonyPatchAll";
    internal const string BaseAttribute = "HarmonyLib.HarmonyAttribute";

    /// <summary>The attributes derived from HarmonyAttribute. PatchAll processes a class that carries any of them.</summary>
    private static readonly HashSet<string> PatchClassAttributes = new()
    {
        PatchAttribute, PatchAllAttribute, Attribute("PatchCategory"), Attribute("Priority"), Attribute("Before"),
        Attribute("After"), Attribute("Debug"), Attribute("ReversePatch"), Attribute("Delegate"),
    };

    /// <summary>Harmony names its attributes after what they mark, such as HarmonyPrefix for a Prefix.</summary>
    internal static string Attribute(string marks) => "HarmonyLib.Harmony" + marks;

    internal static bool MarksPatchClass(string attributeType) => PatchClassAttributes.Contains(attributeType);

    /// <summary>A method as DeclaringType::Name, the one key form every part of the scan uses.</summary>
    internal static string MethodKey(string declaringType, string name) => $"{declaringType}::{name}";

    /// <summary>The key of the method a member of this kind compiles to, or null when the scan can't name that method.</summary>
    internal static string? MemberKey(string declaringType, MemberKind kind, string? name) => kind switch
    {
        MemberKind.Method when name != null => MethodKey(declaringType, name),
        MemberKind.Getter when HasPlainAccessors(name) => MethodKey(declaringType, "get_" + name),
        MemberKind.Setter when HasPlainAccessors(name) => MethodKey(declaringType, "set_" + name),
        MemberKind.Constructor => MethodKey(declaringType, ".ctor"),
        MemberKind.StaticConstructor => MethodKey(declaringType, ".cctor"),
        _ => null,
    };

    /// <summary>An explicit interface property is named IScore.Score and its getter IScore.get_Score, so a dotted name gets no key.</summary>
    private static bool HasPlainAccessors(string? property) => property != null && !property.Contains('.');
}
