using Microsoft.CodeAnalysis;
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
    public static bool IsReceiveHandler(IMethodSymbol method, INamedTypeSymbol payload, INamedTypeSymbol protoContract) =>
        method.Parameters.Any(parameter =>
            parameter.Type is INamedTypeSymbol type &&
            SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, payload) &&
            HasAttribute(type.TypeArguments[0], protoContract));

    public static bool HasAttribute(ITypeSymbol type, INamedTypeSymbol attribute) =>
        type.GetAttributes().Any(data => SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute));
}
