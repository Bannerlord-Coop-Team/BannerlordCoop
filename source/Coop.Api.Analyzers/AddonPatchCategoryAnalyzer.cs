using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP003: co-op applies an addon's patches by category, so a Harmony patch class without one is never applied.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AddonPatchCategoryAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP003";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Addon patch has no patch category",
        "'{0}' has no [HarmonyPatchCategory], so co-op never applies it. Use [HarmonyPatchCategory(CoopAddon.HarmonyPatchCategory)].",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Co-op only applies the patch category the addon's CoopAddon.PatchCategory names.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            // Only addons: co-op's own projects apply some patches uncategorized on purpose.
            var addon = start.Compilation.GetTypeByMetadataName("Coop.Api.CoopAddon");
            var patch = start.Compilation.GetTypeByMetadataName("HarmonyLib.HarmonyPatch");
            var category = start.Compilation.GetTypeByMetadataName("HarmonyLib.HarmonyPatchCategory");
            if (addon == null || patch == null || category == null) return;

            start.RegisterSymbolAction(symbolContext =>
                AnalyzeType(symbolContext, patch, category), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, INamedTypeSymbol patch, INamedTypeSymbol category)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var attributes = type.GetAttributes();

        if (!attributes.Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, patch))) return;
        if (attributes.Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, category))) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations.FirstOrDefault(), type.Name));
    }
}
