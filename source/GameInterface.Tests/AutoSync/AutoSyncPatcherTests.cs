using GameInterface.AutoSync;
using GameInterface.Registry.Auto;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Moq;
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace GameInterface.Tests.AutoSync;

/// <summary>Covers that a synced setter's patch still runs when a method calling the setter was patched first.</summary>
public class AutoSyncPatcherTests
{
    private const string Source = @"
namespace SetterInlining
{
    public class Battle
    {
        public int Position { get; set; }

        public void Initialize() => Position = 1;
    }
}";

    private static int setterPrefixCalls;

    // Patching Initialize makes the JIT compile it again, and without the detour the JIT inlines the setter that has no patch yet.
    [Fact]
    public void DetourSetters_SetterPatchRunsInAMethodPatchedEarlier()
    {
        var harmony = new Harmony($"{nameof(AutoSyncPatcherTests)}.{Guid.NewGuid():N}");
        var battle = CompileOptimized(Source).GetType("SetterInlining.Battle", throwOnError: true)!;
        var initialize = AccessTools.Method(battle, "Initialize");
        var registry = new AutoSyncRegistry(Mock.Of<IAutoRegistryFactory>());
        registry.AddProperty(battle.GetProperty("Position"));
        setterPrefixCalls = 0;

        try
        {
            new AutoSyncPatcher(harmony, autoSyncBuilder: null, dynamicHandler: null, serializableTypeMapper: null, registry).DetourSetters();
            harmony.Patch(initialize, prefix: new HarmonyMethod(typeof(AutoSyncPatcherTests), nameof(InitializePrefix)));
            harmony.Patch(
                AccessTools.PropertySetter(battle, "Position"),
                prefix: new HarmonyMethod(typeof(AutoSyncPatcherTests), nameof(SetterPrefix)));

            initialize.Invoke(Activator.CreateInstance(battle), null);

            Assert.Equal(1, setterPrefixCalls);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    // Compiled here, because the JIT never inlines a method of the test assembly, which is built without optimization.
    private static Assembly CompileOptimized(string source)
    {
        var compilation = CSharpCompilation.Create(
            $"{nameof(AutoSyncPatcherTests)}{Guid.NewGuid():N}",
            new[] { CSharpSyntaxTree.ParseText(source) },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }

    private static void InitializePrefix()
    {
    }

    private static void SetterPrefix() => setterPrefixCalls++;
}
