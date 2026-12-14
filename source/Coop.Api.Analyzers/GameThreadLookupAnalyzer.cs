using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP002: a network message handler must look up ids, including <c>ICoopPlayers.TryActAsPlayer</c>'s hero id, inside
/// <c>ICoopGameThread.RunSafe</c>. Handlers run on the network thread, and the object an id names is often registered by an
/// earlier message whose handler is still queued on the game thread.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GameThreadLookupAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP002";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Look up ids on the game thread",
        "'{0}' runs on the network thread here, move it inside ICoopGameThread.RunSafe so it runs after earlier messages registered their objects",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A lookup on the network thread can run before the game thread registers the object, and silently miss it.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var objects = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopObjects");
            var players = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopPlayers");
            var gameThread = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopGameThread");
            var payload = start.Compilation.GetTypeByMetadataName("Coop.Api.Messaging.MessagePayload`1");
            var protoContract = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            if (objects == null || players == null || gameThread == null || payload == null || protoContract == null) return;

            start.RegisterOperationAction(operationContext =>
                AnalyzeInvocation(operationContext, objects, players, gameThread, payload, protoContract), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol objects,
        INamedTypeSymbol players,
        INamedTypeSymbol gameThread,
        INamedTypeSymbol payload,
        INamedTypeSymbol protoContract)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var target = invocation.TargetMethod;
        bool isLookup = SymbolEqualityComparer.Default.Equals(target.ContainingType, objects) ||
            (target.Name == "TryActAsPlayer" && SymbolEqualityComparer.Default.Equals(target.ContainingType, players));
        if (!isLookup) return;

        if (!(context.ContainingSymbol is IMethodSymbol method) ||
            !NetworkMessages.IsReceiveHandler(method, payload, protoContract)) return;

        if (IsInsideRunSafe(invocation, gameThread)) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name));
    }

    // True when an enclosing lambda is the action passed to ICoopGameThread.RunSafe. Walks the syntax and falls back to
    // candidate symbols, because an error anywhere in the lambda, common mid-edit, leaves the call unbound in the operation tree.
    private static bool IsInsideRunSafe(IInvocationOperation invocation, INamedTypeSymbol gameThread)
    {
        foreach (var lambda in invocation.Syntax.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (!(lambda.Parent is ArgumentSyntax argument) ||
                !(argument.Parent?.Parent is InvocationExpressionSyntax outer)) continue;

            var symbolInfo = invocation.SemanticModel!.GetSymbolInfo(outer);
            var target = symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault();
            if (target is IMethodSymbol runSafe && runSafe.Name == "RunSafe" &&
                SymbolEqualityComparer.Default.Equals(runSafe.ContainingType, gameThread))
            {
                return true;
            }
        }

        return false;
    }
}
