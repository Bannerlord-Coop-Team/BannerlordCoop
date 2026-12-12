using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP001: a message sent through <c>ICoopNetwork</c> must be a <c>[ProtoContract]</c>, otherwise sending it throws at runtime.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NetworkMessageContractAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP001";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Network message must be a [ProtoContract]",
        "'{0}' is sent over the network but has no [ProtoContract], so sending it throws",
        "CoopApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Co-op serializes network messages with protobuf-net, which only handles [ProtoContract] types.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var network = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopNetwork");
            var protoContract = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            if (network == null || protoContract == null) return;

            start.RegisterOperationAction(operationContext =>
                AnalyzeInvocation(operationContext, network, protoContract), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol network, INamedTypeSymbol protoContract)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, network)) return;

        var argument = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "message");
        if (argument == null) return;

        // The argument converts to IMessage, the type that matters is the one before that conversion.
        var value = argument.Value is IConversionOperation conversion && conversion.IsImplicit ? conversion.Operand : argument.Value;
        if (!(value.Type is INamedTypeSymbol messageType) || messageType.TypeKind == TypeKind.Interface) return;

        bool isContract = messageType.GetAttributes()
            .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, protoContract));
        if (isContract) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, argument.Syntax.GetLocation(), messageType.Name));
    }
}
