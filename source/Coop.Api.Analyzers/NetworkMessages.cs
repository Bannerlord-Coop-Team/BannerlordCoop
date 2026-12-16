using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using System.Linq;

namespace Coop.Api.Analyzers;

/// <summary>Recognizes network messages and the handlers that receive them.</summary>
internal static class NetworkMessages
{
    /// <summary>
    /// True when <paramref name="method"/> takes a <c>MessagePayload&lt;T&gt;</c> of a <c>[ProtoContract]</c> message.
    /// Only those messages arrive from the network, and <c>MessageBroker.Publish</c> calls a local event's handlers on
    /// the thread that published it.
    /// </summary>
    private static bool IsReceiveHandler(IMethodSymbol method, INamedTypeSymbol payload, INamedTypeSymbol protoContract) =>
        method.Parameters.Any(parameter =>
            parameter.Type is INamedTypeSymbol type &&
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, payload) &&
            HasAttribute(type.TypeArguments[0], protoContract));

    /// <summary>
    /// The receive handler <paramref name="operation"/> runs in, or null: the nearest enclosing lambda or local function
    /// that is one, such as a lambda passed to <c>CoopHandler.OnServer</c>, or else <paramref name="containingSymbol"/>.
    /// </summary>
    public static IMethodSymbol GetReceiveHandler(
        IOperation operation, ISymbol containingSymbol, INamedTypeSymbol payload, INamedTypeSymbol protoContract)
    {
        for (var parent = operation.Parent; parent != null; parent = parent.Parent)
        {
            var function = parent switch
            {
                IAnonymousFunctionOperation lambda => lambda.Symbol,
                ILocalFunctionOperation localFunction => localFunction.Symbol,
                _ => null,
            };
            if (function != null && IsReceiveHandler(function, payload, protoContract)) return function;
        }

        if (containingSymbol is IMethodSymbol method && IsReceiveHandler(method, payload, protoContract)) return method;
        return null;
    }

    public static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attribute) =>
        symbol.GetAttributes().Any(data => SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute));
}
