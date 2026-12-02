using Mono.Cecil;

namespace CoopCompatScan;

/// <summary>Resolves assemblies from the supplied folders and the framework runtime, and owns what it reads.</summary>
internal sealed class ScanResolver : BaseAssemblyResolver
{
    /// <summary>The file endings Cecil's own folder search tries for an assembly name, in its order.</summary>
    private static readonly string[] Extensions = { ".dll", ".exe" };

    private readonly Dictionary<string, AssemblyDefinition> resolved = new();
    private readonly Dictionary<string, AssemblyResolutionException> failed = new();

    /// <summary>Each search folder's files by name without case, or null for a folder that couldn't be listed.</summary>
    private readonly Dictionary<string, ILookup<string, string>?> filesByFolder = new(StringComparer.Ordinal);
    private readonly List<DllSnapshot> snapshots = new();
    private readonly DefaultAssemblyResolver framework = new();
    private readonly IAssemblyReader assemblies;

    internal ScanResolver(IAssemblyReader assemblies)
    {
        this.assemblies = assemblies;
        // Cecil searches the working directory by default, which has nothing to do with the scanned module.
        RemoveSearchDirectory(".");
        RemoveSearchDirectory("bin");
        framework.RemoveSearchDirectory(".");
        framework.RemoveSearchDirectory("bin");
        Parameters = new ReaderParameters { AssemblyResolver = this, MetadataResolver = new BoundedMetadataResolver(this) };
    }

    /// <summary>What a DLL is read with to resolve through this resolver. Every DLL shares its bounded type lookup.</summary>
    internal ReaderParameters Parameters { get; }

    /// <inheritdoc />
    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (resolved.TryGetValue(name.FullName, out var known)) return known;
        if (failed.TryGetValue(name.FullName, out var failure)) throw failure;
        try
        {
            var found = Find(name);
            resolved[name.FullName] = found;
            return found;
        }
        catch (AssemblyResolutionException exception)
        {
            failed[name.FullName] = exception;
            throw;
        }
    }

    /// <summary>Takes the first candidate file that reads as an assembly, then the framework runtime's own copy.</summary>
    private AssemblyDefinition Find(AssemblyNameReference name)
    {
        // Assembly references identify files in the configured bins, so paths are not assembly names.
        if (name.Name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
            throw new AssemblyResolutionException(name);

        foreach (var file in FilesNamed(name.Name))
        {
            var snapshot = assemblies.Read(file, Parameters);
            if (snapshot.Assembly == null) continue;
            snapshots.Add(snapshot);
            return snapshot.Assembly;
        }
        if (!IsFramework(name.Name)) throw new AssemblyResolutionException(name);

        // The framework resolver has no mod search folders, so it cannot reopen a local copy that was refused above.
        return framework.Resolve(name, Parameters);
    }

    /// <summary>The files on the search path that could hold the named assembly, in search order.</summary>
    private IEnumerable<string> FilesNamed(string assemblyName)
    {
        foreach (var folder in GetSearchDirectories())
        {
            if (!filesByFolder.TryGetValue(folder, out var files))
            {
                files = ListFiles(folder);
                filesByFolder.Add(folder, files);
            }
            if (files == null) continue;

            foreach (var extension in Extensions)
            {
                var fileName = assemblyName + extension;
                foreach (var matching in files[fileName].OrderByDescending(path => Path.GetFileName(path) == fileName))
                    yield return matching;
            }
        }
    }

    /// <summary>Lists a folder once, because Linux file names keep their case and a reference may not match it.</summary>
    private static ILookup<string, string>? ListFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder).OrderBy(path => path, StringComparer.Ordinal)
                .ToLookup(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var snapshot in snapshots) snapshot.Dispose();
            snapshots.Clear();
            resolved.Clear();
            framework.Dispose();
        }
        base.Dispose(disposing);
    }

    private static bool IsFramework(string name) =>
        name is "mscorlib" or "netstandard" ||
        name.StartsWith("System", StringComparison.Ordinal) ||
        name.StartsWith("Microsoft.", StringComparison.Ordinal);
}
