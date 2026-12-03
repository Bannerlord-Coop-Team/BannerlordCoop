using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>Reads which methods a DLL's Harmony patches target, without running any of its code. It reads each patch
/// as one that applies, so a patch Harmony would refuse while the mod loads still counts with the target it names.</summary>
internal interface IHarmonyPatchReader
{
    /// <summary>Reads the patch classes and the manual patch calls in the given types.</summary>
    PatchSites Read(IEnumerable<TypeDefinition> types);
}

/// <inheritdoc cref="IHarmonyPatchReader"/>
internal sealed class HarmonyPatchReader : IHarmonyPatchReader
{
    /// <summary>Harmony's patch types in the order it tests a method against them. The first match decides.</summary>
    private static readonly string[] PatchTypes =
        { "Prefix", "Postfix", "Transpiler", "Finalizer", "ReversePatch", "InnerPrefix", "InnerPostfix" };

    private static readonly PatchSite[] NoSites = Array.Empty<PatchSite>();
    private static readonly string?[] UnknownTarget = { null };

    public PatchSites Read(IEnumerable<TypeDefinition> types)
    {
        var sites = new List<PatchSite>();
        var unreadableBodies = new List<string>();
        foreach (var type in types)
        {
            var bodies = type.Methods.Where(method => method.HasBody).ToArray();
            var readable = bodies.Where(CecilSafe.HasReadableBody).ToArray();
            unreadableBodies.AddRange(bodies.Except(readable).Select(Name));

            sites.AddRange(PatchClassSites(type, readable));
            sites.AddRange(readable.SelectMany(ManualPatchSites));
        }
        return new PatchSites(sites, unreadableBodies);
    }

    /// <summary>The sites of a patch class, settled the way PatchAll does: bulk targets first, else each method's attributes.</summary>
    private static IEnumerable<PatchSite> PatchClassSites(TypeDefinition type, MethodDefinition[] readable)
    {
        var patchMethods = type.Methods.Where(IsPatchMethod).ToArray();
        if (patchMethods.Length == 0) return NoSites;

        // Harmony also reads the attributes of the base types, after the class's own. A base it can't read could set the target.
        var holders = MemberLookup.Chain(type);
        if (holders == null) return OpenSites(patchMethods);
        var attributes = holders.SelectMany(holder => holder.CustomAttributes)
            .Concat(patchMethods.SelectMany(method => method.CustomAttributes))
            .Select(attribute => attribute.AttributeType)
            .ToArray();
        if (attributes.Any(IsCustomHarmonyAttribute)) return OpenSites(patchMethods);
        var marks = holders.SelectMany(holder => holder.CustomAttributes).Select(attribute => attribute.AttributeType.FullName).ToArray();
        if (!marks.Any(HarmonyNames.MarksPatchClass)) return NoSites;
        // [HarmonyPatchAll] patches every member of the type and never asks the providers. The scan doesn't list those members.
        if (marks.Contains(HarmonyNames.PatchAllAttribute)) return OpenSites(patchMethods);

        var classTarget = holders.Aggregate(default(AttributeTarget), (target, holder) => AttributeTarget.From(holder, target));
        var methodTargets = patchMethods.Select(method => (Method: method, Target: AttributeTarget.From(method, classTarget))).ToArray();

        // Harmony asks TargetMethods first.
        var provider = FindProvider(type, "TargetMethods") ?? FindProvider(type, "TargetMethod");
        if (provider == null) return methodTargets.Select(patch => new PatchSite(Name(patch.Method), patch.Target.Key));

        // Harmony refuses a class that gives its targets in bulk and also names a member in a patch attribute.
        var isRefused = methodTargets.Any(patch => patch.Target.NamesMember);
        var targets = isRefused || !readable.Contains(provider) ? UnknownTarget : ProvidedTargets(provider);
        return targets.Select(target => new PatchSite(Name(provider), target));
    }

    /// <summary>One site without a target for each patch method.</summary>
    private static IEnumerable<PatchSite> OpenSites(IEnumerable<MethodDefinition> patchMethods) =>
        patchMethods.Select(method => new PatchSite(Name(method), Target: null));

    /// <summary>Harmony reads any attribute derived from its own, and one a mod derives sets its values in a constructor the
    /// scan doesn't run. An attribute type that can't be read could be one of those.</summary>
    private static bool IsCustomHarmonyAttribute(TypeReference attributeType)
    {
        if (attributeType.FullName.StartsWith("HarmonyLib.", StringComparison.Ordinal)) return false;
        var chain = MemberLookup.Chain(attributeType);
        return chain == null || chain.Any(type => type.FullName == HarmonyNames.BaseAttribute);
    }

    /// <summary>Harmony takes the static method that carries the provider's attribute, else the one with its name.</summary>
    private static MethodDefinition? FindProvider(TypeDefinition type, string name)
    {
        var statics = type.Methods.Where(method => method.IsStatic).ToArray();
        return statics.FirstOrDefault(method => HasAttribute(method, HarmonyNames.Attribute(name))) ??
               statics.FirstOrDefault(method => method.Name == name);
    }

    /// <summary>What a TargetMethods or TargetMethod provider returns. A provider that returns nothing readable is one unknown target.</summary>
    private static IReadOnlyList<string?> ProvidedTargets(MethodDefinition provider) =>
        IlValues.ReturnedValues(provider).Select(Key).DefaultIfEmpty(null).Distinct().ToArray();

    private static bool IsPatchMethod(MethodDefinition method)
    {
        if (!method.IsStatic) return false;
        var patchType = PatchTypes.FirstOrDefault(type => method.Name == type || HasAttribute(method, HarmonyNames.Attribute(type)));
        // A reverse patch copies the original into its stand-in and leaves the original undetoured.
        return patchType is not (null or "ReversePatch");
    }

    private static bool HasAttribute(MethodDefinition method, string attributeType) =>
        method.CustomAttributes.Any(attribute => attribute.AttributeType.FullName == attributeType);

    /// <summary>One site for each Harmony.Patch call in the method. The call's first value is the Harmony instance.</summary>
    private static IEnumerable<PatchSite> ManualPatchSites(MethodDefinition method) =>
        IlValues.Calls(method)
            .Where(call => call.Method.Name == "Patch" && call.Method.DeclaringType.FullName == HarmonyNames.Harmony)
            .Select(call => new PatchSite(Name(method), Key(call.Arguments.ElementAtOrDefault(1))));

    private static string Name(MethodDefinition method) => HarmonyNames.MethodKey(method.DeclaringType.FullName, method.Name);

    /// <summary>The method a tracked value names, when it names one.</summary>
    private static string? Key(IlValue? value) => (value as MethodValue)?.Key;

    /// <summary>What the [HarmonyPatch] attributes on a class and one of its patch methods add up to.</summary>
    /// <param name="Unknown">True when an attribute's arguments couldn't be read, so the target can't be known.</param>
    private readonly record struct AttributeTarget(string? Type, string? Method, MemberKind? Kind, bool HasArgumentTypes, bool Unknown)
    {
        /// <summary>True when Harmony would refuse these attributes next to a bulk target provider.</summary>
        internal bool NamesMember => Method != null || Kind is not (null or MemberKind.Method) || HasArgumentTypes || Unknown;

        /// <summary>The target method, or null when the attributes don't settle one the scan can name.</summary>
        internal string? Key => Type == null || Unknown ? null : HarmonyNames.MemberKey(Type, Kind ?? MemberKind.Method, Method);

        /// <summary>Applies the owner's [HarmonyPatch] attributes over the inherited target, later attributes winning.</summary>
        internal static AttributeTarget From(ICustomAttributeProvider owner, AttributeTarget inherited) =>
            owner.CustomAttributes.Where(attribute => attribute.AttributeType.FullName == HarmonyNames.PatchAttribute)
                .Select(Parse).Aggregate(inherited, (target, next) => target.Merge(next));

        private AttributeTarget Merge(AttributeTarget next) =>
            new(next.Type ?? Type, next.Method ?? Method, next.Kind ?? Kind, HasArgumentTypes || next.HasArgumentTypes, Unknown || next.Unknown);

        /// <summary>The target pieces one [HarmonyPatch] attribute sets.</summary>
        private static AttributeTarget Parse(CustomAttribute attribute)
        {
            // Decoding needs Harmony's MethodType enum, so without Harmony on the search path the target stays unknown.
            if (CecilSafe.Arguments(attribute) is not { } arguments) return new AttributeTarget { Unknown = true };

            var target = default(AttributeTarget);
            var names = new List<string>();
            foreach (var argument in arguments)
            {
                switch (argument.Value)
                {
                    case TypeReference type when !MemberLookup.CanDeclareMembers(type):
                        target = target with { Unknown = true };
                        break;
                    case TypeReference type:
                        target = target with { Type = type.GetElementType().FullName };
                        break;
                    case string name:
                        names.Add(name);
                        break;
                    // A MethodType the scan has no key for, such as Enumerator, gives no key.
                    case int kind when argument.Type.FullName == HarmonyNames.MethodType:
                        target = target with { Kind = (MemberKind)kind };
                        break;
                    case CustomAttributeArgument[] when argument.Type.FullName == "System.Type[]":
                        target = target with { HasArgumentTypes = true };
                        break;
                }
            }

            // One string is the method name. Two start with a type name, which Harmony looks up while running.
            return target with { Method = names.FirstOrDefault(), Unknown = target.Unknown || names.Count > 1 };
        }
    }
}
