using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP005: co-op gives every <c>[ProtoContract]</c> type a network id from its full name, so an addon's message in the
/// global namespace or one of co-op's can share a name with co-op's or another mod's and lose its id.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MessageNamespaceAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP005";

    // The root namespaces co-op's own assemblies use.
    private static readonly ImmutableHashSet<string> CoopRoots =
        ImmutableHashSet.Create("Common", "Coop", "GameInterface", "Missions", "AutoSync");

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Network type outside the mod's own namespace",
        "'{0}' is {1}, so its full name can match co-op's or another mod's type and lose its network id. Move it into the mod's own namespace.",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Co-op maps network types by full name, and two types with the same full name share one network id.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            // Addons compile against Coop.Api. Co-op's own projects use these namespaces but don't load these analyzers.
            var addon = start.Compilation.GetTypeByMetadataName("Coop.Api.CoopAddon");
            var protoContract = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            if (addon == null || protoContract == null) return;

            start.RegisterSymbolAction(symbolContext => AnalyzeType(symbolContext, protoContract), SymbolKind.NamedType);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, INamedTypeSymbol protoContract)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!NetworkMessages.HasAttribute(type, protoContract)) return;

        string reason;
        if (type.ContainingNamespace.IsGlobalNamespace)
        {
            reason = "in the global namespace";
        }
        else
        {
            var root = type.ContainingNamespace.ToDisplayString().Split('.').First();
            if (!CoopRoots.Contains(root)) return;

            reason = $"in co-op's '{root}' namespace";
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations.FirstOrDefault(), type.Name, reason));
    }
}
