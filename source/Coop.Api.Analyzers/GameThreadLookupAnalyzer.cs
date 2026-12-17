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
/// earlier message whose handler is still queued on the game thread. A handler a <c>CoopHandler</c> subscribes with
/// <c>OnServer</c>, <c>OnClient</c> or <c>OnBoth</c> already runs inside <c>RunSafe</c>, unless it passes
/// <c>runOnGameThread: false</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GameThreadLookupAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP002";

    // The CoopHandler subscribe methods' parameter that opts a handler out of the game thread.
    private const string RunOnGameThreadParameter = "runOnGameThread";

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
            var symbols = Symbols.TryCreate(start.Compilation);
            if (symbols == null) return;

            start.RegisterOperationAction(operationContext => AnalyzeInvocation(operationContext, symbols), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, Symbols symbols)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var target = invocation.TargetMethod;
        bool isLookup = SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.Objects) ||
            (target.Name == "TryActAsPlayer" && SymbolEqualityComparer.Default.Equals(target.ContainingType, symbols.Players));
        if (!isLookup) return;

        var handler = NetworkMessages.GetReceiveHandler(invocation, context.ContainingSymbol, symbols.Payload, symbols.ProtoContract);
        if (handler == null) return;

        if (IsInGameThreadLambda(invocation, symbols.GameThread, symbols.CoopHandler) ||
            IsSubscribedOnGameThread(handler, invocation.SemanticModel!, symbols.CoopHandler)) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Syntax.GetLocation(), invocation.TargetMethod.Name));
    }

    // True when an enclosing lambda is the action passed to ICoopGameThread.RunSafe, or the handler passed to a CoopHandler
    // subscribe method that runs it there. Walks the syntax and falls back to candidate symbols, because an error anywhere
    // in the lambda, common mid-edit, leaves the call unbound in the operation tree.
    private static bool IsInGameThreadLambda(IInvocationOperation invocation, INamedTypeSymbol gameThread, INamedTypeSymbol coopHandler)
    {
        var model = invocation.SemanticModel!;
        foreach (var lambda in invocation.Syntax.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (lambda.Parent is not ArgumentSyntax argument ||
                argument.Parent?.Parent is not InvocationExpressionSyntax outer) continue;

            var symbolInfo = model.GetSymbolInfo(outer);
            if ((symbolInfo.Symbol ?? symbolInfo.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol target) continue;

            if (target.Name == "RunSafe" && SymbolEqualityComparer.Default.Equals(target.ContainingType, gameThread)) return true;
            if (RunsHandlerOnGameThread(outer, target, model, coopHandler)) return true;
        }

        return false;
    }

    // True when the call is a CoopHandler subscribe method, one taking runOnGameThread, that doesn't pass false for it.
    // Reads the argument from syntax, so it also works on the candidate symbol of a call that doesn't bind.
    private static bool RunsHandlerOnGameThread(InvocationExpressionSyntax call, IMethodSymbol target, SemanticModel model, INamedTypeSymbol coopHandler)
    {
        if (!SymbolEqualityComparer.Default.Equals(target.ContainingType, coopHandler) ||
            !target.Parameters.Any(parameter => parameter.Name == RunOnGameThreadParameter)) return false;

        var runOnGameThread = call.ArgumentList.Arguments
            .Where((argument, position) => ParameterNameOf(argument, position, target) == RunOnGameThreadParameter)
            .FirstOrDefault();
        if (runOnGameThread == null) return true;

        return model.GetConstantValue(runOnGameThread.Expression) is not { HasValue: true, Value: false };
    }

    private static string? ParameterNameOf(ArgumentSyntax argument, int position, IMethodSymbol target) =>
        argument.NameColon?.Name.Identifier.ValueText ?? target.Parameters.ElementAtOrDefault(position)?.Name;

    // True when the handler's class passes it to a CoopHandler subscribe method, the ones taking runOnGameThread, without
    // opting out. Only searches the tree being analyzed, since the semantic model of another tree isn't available here.
    private static bool IsSubscribedOnGameThread(IMethodSymbol method, SemanticModel model, INamedTypeSymbol coopHandler)
    {
        var calls = method.ContainingType.DeclaringSyntaxReferences
            .Where(declaration => declaration.SyntaxTree == model.SyntaxTree)
            .SelectMany(declaration => declaration.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>());

        foreach (var call in calls)
        {
            if (model.GetOperation(call) is not IInvocationOperation subscribe) continue;

            if (PassesAsHandler(subscribe, method) && RunsHandlerOnGameThread(call, subscribe.TargetMethod, model, coopHandler)) return true;
        }

        return false;
    }

    // True when the call's handler argument is a method reference to method.
    private static bool PassesAsHandler(IInvocationOperation subscribe, IMethodSymbol method)
    {
        var handler = subscribe.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == "handler")?.Value;
        return handler is IDelegateCreationOperation { Target: IMethodReferenceOperation reference } &&
            SymbolEqualityComparer.Default.Equals(reference.Method.OriginalDefinition, method.OriginalDefinition);
    }

    private sealed class Symbols
    {
        private Symbols(Compilation compilation)
        {
            Objects = compilation.GetTypeByMetadataName("Coop.Api.ICoopObjects");
            Players = compilation.GetTypeByMetadataName("Coop.Api.ICoopPlayers");
            GameThread = compilation.GetTypeByMetadataName("Coop.Api.ICoopGameThread");
            Payload = compilation.GetTypeByMetadataName("Coop.Api.Messaging.MessagePayload`1");
            ProtoContract = compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            CoopHandler = compilation.GetTypeByMetadataName("Coop.Api.Messaging.CoopHandler");
        }

        public INamedTypeSymbol Objects { get; }
        public INamedTypeSymbol Players { get; }
        public INamedTypeSymbol GameThread { get; }
        public INamedTypeSymbol Payload { get; }
        public INamedTypeSymbol ProtoContract { get; }
        public INamedTypeSymbol CoopHandler { get; }

        // Null when the compilation lacks one of them, such as a project that doesn't reference Coop.Api.
        public static Symbols TryCreate(Compilation compilation)
        {
            var symbols = new Symbols(compilation);
            bool complete = symbols.Objects != null && symbols.Players != null && symbols.GameThread != null &&
                symbols.Payload != null && symbols.ProtoContract != null && symbols.CoopHandler != null;
            return complete ? symbols : null;
        }
    }
}
