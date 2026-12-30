using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>COOP007: co-op creates a <c>CoopAddon</c> through its public parameterless constructor.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AddonConstructorAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP007";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "CoopAddon needs a public parameterless constructor",
        "'{0}' has no public parameterless constructor, so co-op can't create it and skips the addon",
        "CoopApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Co-op creates each CoopAddon with Activator.CreateInstance, which needs a public parameterless constructor.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var addon = start.Compilation.GetTypeByMetadataName("Coop.Api.CoopAddon");
            if (addon == null) return;

            start.RegisterSymbolAction(symbolContext => AnalyzeType(symbolContext, addon), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, INamedTypeSymbol addon)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!CoopAddons.IsAddonClass(type, addon)) return;

        if (type.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 0 && constructor.DeclaredAccessibility == Accessibility.Public)) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations.FirstOrDefault(), type.Name));
    }
}
