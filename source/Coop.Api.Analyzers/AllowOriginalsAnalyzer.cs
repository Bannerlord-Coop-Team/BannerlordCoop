using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP004: <c>ICoopPatchPolicy.AllowOriginals</c> is only for applying a received message. Anywhere else it hides the
/// side effects from co-op's patches, so they never replicate and new objects never get ids.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AllowOriginalsAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP004";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "AllowOriginals outside a received message handler",
        "AllowOriginals is only for applying a received message. Here its side effects wouldn't replicate, so let co-op's patches run instead. If this method applies a received message for a handler, call AllowOriginals in that handler.",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Inside AllowOriginals co-op's patches stand down, so nothing replicates and created objects get no co-op id.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var patchPolicy = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopPatchPolicy");
            var payload = start.Compilation.GetTypeByMetadataName("Coop.Api.Messaging.MessagePayload`1");
            var protoContract = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            if (patchPolicy == null || payload == null || protoContract == null) return;

            start.RegisterOperationAction(operationContext =>
                AnalyzeInvocation(operationContext, patchPolicy, payload, protoContract), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol patchPolicy,
        INamedTypeSymbol payload,
        INamedTypeSymbol protoContract)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.Name != "AllowOriginals" ||
            !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, patchPolicy)) return;

        if (context.ContainingSymbol is IMethodSymbol method &&
            NetworkMessages.IsReceiveHandler(method, payload, protoContract)) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation()));
    }
}
