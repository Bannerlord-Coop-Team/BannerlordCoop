using Microsoft.CodeAnalysis;

namespace Coop.Api.Analyzers;

/// <summary>Recognizes the classes co-op creates as coop addons.</summary>
internal static class CoopAddons
{
    /// <summary>True for a class co-op creates when it loads the addon: concrete and derived from <c>CoopAddon</c>.</summary>
    public static bool IsAddonClass(INamedTypeSymbol type, INamedTypeSymbol addon)
    {
        if (type.TypeKind != TypeKind.Class || type.IsAbstract) return false;

        for (var baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType, addon)) return true;
        }

        return false;
    }
}
