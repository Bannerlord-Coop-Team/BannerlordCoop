using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>How a reflection lookup searches from the type it names.</summary>
internal enum LookupScope
{
    /// <summary>Only the named type's own members, as AccessTools.DeclaredMethod does.</summary>
    DeclaredOnly,

    /// <summary>The named type and its base types, as AccessTools.Method does.</summary>
    WithBases,

    /// <summary>The same, narrowed by binding flags the scan doesn't read, as Type.GetMethod does.</summary>
    WithBasesFiltered,
}

/// <summary>Works out which method a reflection lookup in patch code returns, by the rules Harmony and reflection run it with.</summary>
internal static class MemberLookup
{
    /// <summary>What a call gives back when it is a lookup the scan follows, else Unknown.</summary>
    internal static IlValue Returned(MethodReference callee, IlValue[] arguments)
    {
        var type = callee.DeclaringType.FullName;
        var name = callee.Name;
        // A lookup by a "Type:Name" string is not read, because Harmony finds that type while running.
        if (arguments is not [TypeValue owner, _, ..] || !CanDeclareMembers(owner.Reference)) return IlValue.Unknown;
        if (type == HarmonyNames.AccessTools) return AccessToolsLookup(name, owner, arguments);

        // Type.GetMethod also finds methods on base types, so the declaring type must be looked up.
        if (type == "System.Type" && name == "GetMethod" && arguments[1] is StringValue { Text: var method })
            return Found(DeclaringType(owner, method, MemberKind.Method, LookupScope.WithBasesFiltered), MemberKind.Method, method);

        return IlValue.Unknown;
    }

    /// <summary>The type and its base types below System.Object, or null when one of them can't be read.</summary>
    internal static List<TypeDefinition>? Chain(TypeReference start)
    {
        var chain = new List<TypeDefinition>();
        for (TypeReference? current = start; current != null && current.FullName != "System.Object";)
        {
            var definition = CecilSafe.Resolve(current);
            // A base loop across DLLs never reaches System.Object.
            if (definition == null || chain.Contains(definition)) return null;
            chain.Add(definition);
            current = definition.BaseType;
        }
        return chain;
    }

    private static IlValue AccessToolsLookup(string name, TypeValue owner, IlValue[] arguments)
    {
        if (name == "GetDeclaredConstructors") return DeclaredConstructors(owner, arguments[1]);
        if (name == "Constructor")
        {
            // (Type, Type[] parameters = null, bool searchForStatic = false)
            if (arguments is not [_, var parameters, IntValue { Number: var searchForStatic }]) return IlValue.Unknown;
            if (TypeNames(parameters) is not { } parameterTypes) return IlValue.Unknown;
            var constructor = searchForStatic != 0 ? MemberKind.StaticConstructor : MemberKind.Constructor;
            return Found(ConstructorOwner(owner, constructor, parameterTypes), constructor, name: null);
        }

        if (arguments[1] is not StringValue { Text: var member }) return IlValue.Unknown;
        (MemberKind Kind, LookupScope Scope)? lookup = name switch
        {
            "Method" => (MemberKind.Method, LookupScope.WithBases),
            "DeclaredMethod" => (MemberKind.Method, LookupScope.DeclaredOnly),
            "PropertyGetter" => (MemberKind.Getter, LookupScope.WithBases),
            "PropertySetter" => (MemberKind.Setter, LookupScope.WithBases),
            _ => null,
        };
        if (lookup is not { } followed) return IlValue.Unknown;
        return Found(DeclaringType(owner, member, followed.Kind, followed.Scope), followed.Kind, member);
    }

    /// <summary>GetDeclaredConstructors(Type, bool? searchForStatic = null). False asks for instance constructors, true for static, null for both.</summary>
    private static IlValue DeclaredConstructors(TypeValue owner, IlValue searchForStatic)
    {
        if (searchForStatic is not (NullValue or IntValue)) return IlValue.Unknown;
        var constructors = CecilSafe.Resolve(owner.Reference)?.Methods.Where(method => method.IsConstructor);
        if (constructors == null) return IlValue.Unknown;

        if (searchForStatic is IntValue { Number: var flag })
            constructors = constructors.Where(constructor => constructor.IsStatic == (flag != 0));
        var found = constructors.Select(constructor =>
            Found(owner.FullName, constructor.IsStatic ? MemberKind.StaticConstructor : MemberKind.Constructor, name: null));
        return new ArrayValue(found.Distinct().ToArray());
    }

    /// <summary>The type that declares the member a lookup returns, or null when that isn't settled.</summary>
    private static string? DeclaringType(TypeValue owner, string name, MemberKind kind, LookupScope scope)
    {
        if (scope == LookupScope.DeclaredOnly)
        {
            // A declared only lookup can return nothing else, so the named type stands when it can't be read.
            var named = CecilSafe.Resolve(owner.Reference);
            return named == null || Declares(named, name, kind) ? owner.FullName : null;
        }

        var chain = Chain(owner.Reference);
        if (chain == null) return null;
        // BindingFlags.IgnoreCase can match another spelling of the name, so a filtered lookup stays open.
        if (scope == LookupScope.WithBasesFiltered && chain.Any(type => DeclaresOtherSpelling(type, name))) return null;
        var declaring = chain.Where(type => Declares(type, name, kind)).ToArray();
        // One declaring type is the only place the lookup can land.
        if (declaring.Length <= 1) return declaring.FirstOrDefault()?.FullName;

        // With more, the named type's own member wins when every overload takes the same parameters. Binding flags
        // can hide that member, so a filtered lookup stays open.
        var namedTypeDeclares = scope == LookupScope.WithBases && declaring[0] == chain[0];
        var parameterLists = declaring.SelectMany(type => ParameterLists(type, name, kind)).Distinct().Count();
        return namedTypeDeclares && parameterLists == 1 ? declaring[0].FullName : null;
    }

    /// <summary>The type whose constructor a lookup by parameter types returns, or null when that isn't settled.</summary>
    private static string? ConstructorOwner(TypeValue owner, MemberKind constructor, IReadOnlyList<string> parameterTypes)
    {
        // Any match but the named type's constructor with exactly these types depends on conversions the scan doesn't follow.
        var isStatic = constructor == MemberKind.StaticConstructor;
        var declares = CecilSafe.Resolve(owner.Reference)?.Methods.Any(m =>
            m.IsConstructor && m.IsStatic == isStatic && TypeNames(m.Parameters).SequenceEqual(parameterTypes));
        return declares == true ? owner.FullName : null;
    }

    /// <summary>A method value on the type that declares the member, or Unknown when that couldn't be settled.</summary>
    private static IlValue Found(string? declaringType, MemberKind kind, string? name) =>
        declaringType != null && HarmonyNames.MemberKey(declaringType, kind, name) is { } key ? new MethodValue(key) : IlValue.Unknown;

    /// <summary>A type parameter, array, pointer or by-ref type has no members of its own for a patch to target.</summary>
    internal static bool CanDeclareMembers(TypeReference type) => type is GenericInstanceType || type is not (GenericParameter or TypeSpecification);

    private static bool Declares(TypeDefinition type, string name, MemberKind kind) => kind switch
    {
        MemberKind.Getter => type.Properties.Any(p => p.Name == name && p.GetMethod != null),
        MemberKind.Setter => type.Properties.Any(p => p.Name == name && p.SetMethod != null),
        _ => type.Methods.Any(m => m.Name == name),
    };

    private static bool DeclaresOtherSpelling(TypeDefinition type, string name) =>
        type.Methods.Any(m => m.Name != name && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The parameter types of each member the type declares under the name.</summary>
    private static IEnumerable<string> ParameterLists(TypeDefinition type, string name, MemberKind kind)
    {
        var parameters = kind == MemberKind.Method
            ? type.Methods.Where(m => m.Name == name).Select(m => m.Parameters)
            : type.Properties.Where(p => p.Name == name).Select(p => p.Parameters);
        return parameters.Select(list => string.Join(",", TypeNames(list)));
    }

    /// <summary>The types a Type[] argument lists (none for null), or null when the scan can't read each of them.</summary>
    private static string[]? TypeNames(IlValue parameterTypes) => parameterTypes switch
    {
        NullValue => Array.Empty<string>(),
        ArrayValue { Items: var items } when items.All(item => item is TypeValue) =>
            items.Select(item => ((TypeValue)item).Reference.FullName).ToArray(),
        _ => null,
    };

    private static IEnumerable<string> TypeNames(IEnumerable<ParameterDefinition> parameters) =>
        parameters.Select(parameter => parameter.ParameterType.FullName);
}
