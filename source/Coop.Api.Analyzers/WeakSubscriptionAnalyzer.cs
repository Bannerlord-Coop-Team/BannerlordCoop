using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP006: <c>IMessageBroker.Subscribe</c> holds the subscription's target weakly. A lambda that captures a local or a
/// parameter targets a closure only the subscription holds, and a static method has no target, so both are dropped.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WeakSubscriptionAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP006";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Subscription is dropped",
        "The broker holds subscriptions weakly, and {0}, so it is dropped and stops being called. Subscribe a method of the handler instead.",
        "CoopApi",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Only a subscription whose target stays alive, such as a method of the handler, keeps being called.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var broker = start.Compilation.GetTypeByMetadataName("Coop.Api.Messaging.IMessageBroker");
            if (broker == null) return;

            start.RegisterOperationAction(operationContext => AnalyzeInvocation(operationContext, broker), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol broker)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (invocation.TargetMethod.Name != "Subscribe" ||
            !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, broker)) return;

        if (invocation.Arguments.FirstOrDefault()?.Value is not IDelegateCreationOperation creation) return;

        string reason = creation.Target switch
        {
            IAnonymousFunctionOperation lambda when CapturesLocals(lambda) => "this lambda captures a variable",
            IMethodReferenceOperation reference when reference.Method.IsStatic => $"'{reference.Method.Name}' is static",
            _ => null,
        };
        if (reason == null) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, creation.Syntax.GetLocation(), reason));
    }

    // Capturing only this keeps the handler as the target, which stays alive.
    private static bool CapturesLocals(IAnonymousFunctionOperation lambda)
    {
        var dataFlow = lambda.SemanticModel!.AnalyzeDataFlow(lambda.Syntax);
        return dataFlow.Succeeded && dataFlow.CapturedInside.Any(symbol =>
            symbol is not IParameterSymbol { IsThis: true } && !IsDeclaredInside(lambda, symbol));
    }

    // CapturedInside also lists variables the lambda declares itself that a lambda nested in it captures.
    private static bool IsDeclaredInside(IAnonymousFunctionOperation lambda, ISymbol symbol)
    {
        var location = symbol.Locations.FirstOrDefault();
        return location != null && lambda.Syntax.Span.Contains(location.SourceSpan);
    }
}
