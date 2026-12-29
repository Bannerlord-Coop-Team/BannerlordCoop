using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>COOP008: co-op only loads <c>*.CoopAddon.dll</c> files, so an addon's assembly name has to end in .CoopAddon.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AddonAssemblyNameAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP008";

    // Mirrors AddonFileFinder.AddonFilePattern, which this analyzer can't reference.
    private const string Suffix = ".CoopAddon";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        $"Addon assembly name must end in {Suffix}",
        $"'{{0}}' is in assembly '{{1}}', but co-op only loads *{Suffix}.dll files. Set the AssemblyName to end in {Suffix}.",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: $"Co-op finds addons by searching the mod's bin folder for *{Suffix}.dll, so any other name never loads.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var addon = start.Compilation.GetTypeByMetadataName("Coop.Api.CoopAddon");
            string assemblyName = start.Compilation.AssemblyName;
            if (addon == null || assemblyName == null || assemblyName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return;

            start.RegisterSymbolAction(symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                if (!CoopAddons.IsAddonClass(type, addon)) return;

                symbolContext.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations.FirstOrDefault(), type.Name, assemblyName));
            }, SymbolKind.NamedType);
        });
    }
}
