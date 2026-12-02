using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>Bounds type lookups because Cecil can recursively follow type forwarders across assemblies.</summary>
internal sealed class BoundedMetadataResolver : MetadataResolver
{
    /// <summary>Caps recursive type forwarding and nested type lookups.</summary>
    private const int MaxDepth = 32;

    private int depth;

    internal BoundedMetadataResolver(IAssemblyResolver assemblyResolver) : base(assemblyResolver)
    {
    }

    /// <inheritdoc />
    public override TypeDefinition? Resolve(TypeReference type)
    {
        if (depth == MaxDepth) return null;
        depth++;
        try
        {
            return base.Resolve(type);
        }
        finally
        {
            depth--;
        }
    }
}
