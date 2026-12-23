using GameInterface.Services.Modules;
using Mono.Cecil;
using System;
using System.IO;
using Xunit;
using CecilTypeAttributes = Mono.Cecil.TypeAttributes;

namespace GameInterface.Tests.Services.Modules;

/// <summary>What in a written assembly comes from an assembly that doesn't exist.</summary>
public enum MissingDependency
{
    None,
    BaseType,
    AssemblyAttribute,
}

/// <summary>
/// Covers loading an optional assembly, where a missing, corrupt or dependency-broken file must read as unloadable.
/// </summary>
public class OptionalAssemblyLoaderTests : IDisposable
{
    private const string AssemblyFile = "Missions.Naval.dll";

    private readonly string directory = Path.Combine(Path.GetTempPath(), $"optional-loader-{Guid.NewGuid():N}");

    // Gives each test its own empty folder to ship assemblies into.
    public OptionalAssemblyLoaderTests()
    {
        Directory.CreateDirectory(directory);
    }

    // Removes the test folder; a loaded assembly can keep its file locked, which doesn't matter for the next test.
    public void Dispose()
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [Fact]
    public void TryLoad_MissingFile_IsFalse()
    {
        Assert.False(new OptionalAssemblyLoader().TryLoad(Path.Combine(directory, AssemblyFile), out var assembly));
        Assert.Null(assembly);
    }

    [Fact]
    public void TryLoad_ZeroByteFile_IsFalse()
    {
        File.WriteAllBytes(Path.Combine(directory, AssemblyFile), Array.Empty<byte>());

        Assert.False(new OptionalAssemblyLoader().TryLoad(Path.Combine(directory, AssemblyFile), out var assembly));
        Assert.Null(assembly);
    }

    [Fact]
    public void TryLoad_NotAnAssembly_IsFalse()
    {
        File.WriteAllBytes(Path.Combine(directory, AssemblyFile), new byte[] { 0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03 });

        Assert.False(new OptionalAssemblyLoader().TryLoad(Path.Combine(directory, AssemblyFile), out var assembly));
        Assert.Null(assembly);
    }

    // A partial deploy can ship the dll without a dependency; its types then fail to resolve.
    [Fact]
    public void TryLoad_TypeFromMissingDependency_IsFalse()
    {
        WriteAssembly(Path.Combine(directory, AssemblyFile), MissingDependency.BaseType);

        Assert.False(new OptionalAssemblyLoader().TryLoad(Path.Combine(directory, AssemblyFile), out var assembly));
        Assert.Null(assembly);
    }

    [Fact]
    public void TryLoad_ValidAssembly_ReturnsIt()
    {
        string path = Path.Combine(directory, AssemblyFile);
        WriteAssembly(path, MissingDependency.None);

        Assert.True(new OptionalAssemblyLoader().TryLoad(Path.Combine(directory, AssemblyFile), out var assembly));
        Assert.NotNull(assembly.GetType("Probe.Shipped"));
    }

    // Writes a uniquely named assembly with one public type.
    internal static void WriteAssembly(string path, MissingDependency missingDependency)
    {
        string name = $"OptionalProbe{Guid.NewGuid():N}";
        var definition = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(1, 0, 0, 0)), name, ModuleKind.Dll);
        var module = definition.MainModule;

        TypeReference baseType = module.TypeSystem.Object;
        if (missingDependency != MissingDependency.None)
        {
            var missing = new AssemblyNameReference($"MissingOptionalDependency{Guid.NewGuid():N}", new Version(1, 0, 0, 0));
            module.AssemblyReferences.Add(missing);
            if (missingDependency == MissingDependency.BaseType)
            {
                baseType = new TypeReference("Missing", "Base", module, missing);
            }
            else
            {
                var attribute = new TypeReference("Missing", "SomeAttribute", module, missing);
                definition.CustomAttributes.Add(new CustomAttribute(
                    new MethodReference(".ctor", module.TypeSystem.Void, attribute) { HasThis = true }));
            }
        }

        module.Types.Add(new TypeDefinition("Probe", "Shipped", CecilTypeAttributes.Public | CecilTypeAttributes.Class, baseType));
        definition.Write(path);
    }
}
