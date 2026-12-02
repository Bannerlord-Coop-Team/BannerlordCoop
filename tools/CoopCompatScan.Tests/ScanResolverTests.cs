using Mono.Cecil;

namespace CoopCompatScan.Tests;

/// <summary>The resolver finds a dependency among the files of its search folders.</summary>
public sealed class ScanResolverTests : IDisposable
{
    private readonly TempModules modules = new();
    private readonly ScanResolver resolver = new(new AssemblyReader());

    [Fact]
    public void DependencyIsFoundWhenItsFileNameDiffersInCase()
    {
        // Linux keeps the case of file names, and mods ship DLLs named differently from their references.
        var name = AssemblyNameReference.Parse(typeof(ScanResolverTests).Assembly.FullName);
        TempModules.CopyFixtures(modules.Root, name.Name.ToUpperInvariant() + ".DLL");
        resolver.AddSearchDirectory(modules.Root);

        var resolved = resolver.Resolve(name);

        Assert.Equal(name.FullName, resolved.Name.FullName);
    }

    [Fact]
    public void SearchFolderThatIsGoneDoesNotStopTheSearch()
    {
        var name = AssemblyNameReference.Parse(typeof(ScanResolverTests).Assembly.FullName);
        TempModules.CopyFixtures(modules.Root, name.Name + ".dll");
        resolver.AddSearchDirectory(Path.Combine(modules.Root, "Removed"));
        resolver.AddSearchDirectory(modules.Root);

        var resolved = resolver.Resolve(name);

        Assert.Equal(name.FullName, resolved.Name.FullName);
    }

    public void Dispose()
    {
        resolver.Dispose();
        modules.Dispose();
    }
}
