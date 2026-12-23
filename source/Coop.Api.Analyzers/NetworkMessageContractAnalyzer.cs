using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>
/// COOP001: a message sent through <c>ICoopNetwork</c> must be a <c>[ProtoContract]</c> that protobuf-net can round trip:
/// a class needs a parameterless constructor, and a type with fields needs <c>[ProtoMember]</c>s.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NetworkMessageContractAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "COOP001";

    private static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor(
        DiagnosticId,
        "Network message must be a valid [ProtoContract]",
        "'{0}' is sent over the network but {1}",
        "CoopApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Co-op serializes network messages with protobuf-net, which only handles [ProtoContract] types, creates a class through its parameterless constructor and sends only [ProtoMember]s.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            var network = start.Compilation.GetTypeByMetadataName("Coop.Api.ICoopNetwork");
            var protoContract = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoContractAttribute");
            var protoMember = start.Compilation.GetTypeByMetadataName("ProtoBuf.ProtoMemberAttribute");
            if (network == null || protoContract == null || protoMember == null) return;

            start.RegisterOperationAction(operationContext =>
                AnalyzeInvocation(operationContext, network, protoContract, protoMember), OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        INamedTypeSymbol network,
        INamedTypeSymbol protoContract,
        INamedTypeSymbol protoMember)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, network)) return;

        var argument = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "message");
        if (argument == null) return;

        // The argument converts to IMessage, the type that matters is the one before that conversion.
        var value = argument.Value;
        if (value is IConversionOperation { IsImplicit: true } conversion) value = conversion.Operand;
        if (value.Type is not INamedTypeSymbol messageType || messageType.TypeKind == TypeKind.Interface) return;

        string problem = FindProblem(messageType, protoContract, protoMember);
        if (problem == null) return;

        context.ReportDiagnostic(Diagnostic.Create(Rule, argument.Syntax.GetLocation(), messageType.Name, problem));
    }

    private static string FindProblem(INamedTypeSymbol messageType, INamedTypeSymbol protoContract, INamedTypeSymbol protoMember)
    {
        var contract = messageType.GetAttributes()
            .FirstOrDefault(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, protoContract));
        if (contract == null) return "has no [ProtoContract], so sending it throws";

        bool skipsConstructor = HasNamedArgument(contract, "SkipConstructor", value => value is true);
        bool hasParameterlessConstructor = messageType.InstanceConstructors.Any(constructor => constructor.Parameters.Length == 0);
        if (messageType.TypeKind == TypeKind.Class && !skipsConstructor && !hasParameterlessConstructor)
            return "has no parameterless constructor, so receiving it throws";

        // ImplicitFields sends members without [ProtoMember]; its default, None, sends only the marked ones.
        bool implicitFields = HasNamedArgument(contract, "ImplicitFields", value => value is int fields && fields != 0);
        var members = messageType.GetMembers();
        bool hasInstanceFields = members.OfType<IFieldSymbol>().Any(field => !field.IsStatic);
        bool hasProtoMember = members.Any(member => NetworkMessages.HasAttribute(member, protoMember));
        if (!implicitFields && hasInstanceFields && !hasProtoMember)
            return "none of its fields or properties is a [ProtoMember], so they arrive empty";

        return null;
    }

    private static bool HasNamedArgument(AttributeData attribute, string name, System.Func<object, bool> matches) =>
        attribute.NamedArguments.Any(argument => argument.Key == name && matches(argument.Value.Value));
}
