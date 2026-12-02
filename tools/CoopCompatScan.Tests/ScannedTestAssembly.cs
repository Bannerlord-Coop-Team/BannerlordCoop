using Mono.Cecil;

namespace CoopCompatScan.Tests;

/// <summary>Reads this test assembly the way the scanner reads a mod DLL, so the fixtures in it can be scanned.</summary>
public sealed class ScannedTestAssembly : IDisposable
{
    private readonly ScanResolver resolver;
    private readonly DllSnapshot snapshot;

    public ScannedTestAssembly()
    {
        var path = typeof(ScannedTestAssembly).Assembly.Location;
        var assemblies = new AssemblyReader();
        resolver = new ScanResolver(assemblies);
        // Harmony sits next to the test assembly, and the scan needs its MethodType enum to read patch attributes.
        resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);
        snapshot = assemblies.Read(path, resolver.Parameters);
    }

    public TypeDefinition Type(Type fixture) => snapshot.Assembly!.MainModule.GetType(fixture.FullName);

    public void Dispose()
    {
        snapshot.Dispose();
        resolver.Dispose();
    }
}
