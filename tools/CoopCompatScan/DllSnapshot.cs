using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>Whether a DLL holds managed metadata the scan can read, only native code, or couldn't be read.</summary>
internal enum AssemblyKind
{
    Managed,
    Native,
    Unreadable,
}

/// <summary>One DLL as it was on disk when the scan read it. Owns the assembly and the image Cecil keeps reading method bodies from.</summary>
internal sealed class DllSnapshot : IDisposable
{
    private readonly MemoryStream? image;

    private DllSnapshot(AssemblyKind kind, string? sha256, AssemblyDefinition? assembly, MemoryStream? image, string? error)
    {
        Kind = kind;
        Sha256 = sha256;
        Assembly = assembly;
        this.image = image;
        Error = error;
    }

    internal AssemblyKind Kind { get; }

    /// <summary>The hash of the bytes that were read, or null when the file couldn't be opened.</summary>
    internal string? Sha256 { get; }

    /// <summary>Set only for a managed DLL.</summary>
    internal AssemblyDefinition? Assembly { get; }

    /// <summary>Why the DLL couldn't be read. Set only for an unreadable DLL.</summary>
    internal string? Error { get; }

    internal static DllSnapshot Managed(string sha256, AssemblyDefinition assembly, MemoryStream image) =>
        new(AssemblyKind.Managed, sha256, assembly, image, error: null);

    internal static DllSnapshot Native(string sha256) =>
        new(AssemblyKind.Native, sha256, assembly: null, image: null, error: null);

    internal static DllSnapshot Unreadable(string? sha256, string error) =>
        new(AssemblyKind.Unreadable, sha256, assembly: null, image: null, error);

    public void Dispose()
    {
        Assembly?.Dispose();
        image?.Dispose();
    }
}
