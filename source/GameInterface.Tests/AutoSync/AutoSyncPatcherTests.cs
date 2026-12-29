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

/// <summary>Covers that a synced writer's patch still runs when its caller was patched first.</summary>
public class AutoSyncPatcherTests
{
    private const string Source = @"
namespace SetterInlining
{
    public class Battle
    {
        public int Position { get; set; }

        public bool Started;
        public void Start() => Started = true;

        public void Initialize()
        {
            Position = 1;
            Start();
        }
    }
}";

    private static int writerPrefixCalls;

    // Harmony recompiles Initialize when it patches it, before the writer has its own patch.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DetourSyncedWriters_WriterPatchRunsInAMethodPatchedEarlier(bool fieldWriter)
    {
        var harmony = new Harmony($"{nameof(AutoSyncPatcherTests)}.{Guid.NewGuid():N}");
        var battle = CompileOptimized(Source).GetType("SetterInlining.Battle", throwOnError: true)!;
        var initialize = AccessTools.Method(battle, "Initialize");
        var registry = new AutoSyncRegistry(Mock.Of<IAutoRegistryFactory>());
        MethodInfo writer;
        if (fieldWriter)
        {
            writer = AccessTools.Method(battle, "Start");
            registry.AddField(battle.GetField("Started"));
            registry.AddInlinableWriter(battle, writer);
        }
        else
        {
            writer = AccessTools.PropertySetter(battle, "Position");
            registry.AddProperty(battle.GetProperty("Position"));
        }

        writerPrefixCalls = 0;

        try
        {
            new AutoSyncPatcher(harmony, null, null, null, registry).DetourSyncedWriters();
            harmony.Patch(initialize, prefix: new HarmonyMethod(typeof(AutoSyncPatcherTests), nameof(InitializePrefix)));
            harmony.Patch(writer, prefix: new HarmonyMethod(typeof(AutoSyncPatcherTests), nameof(WriterPrefix)));

            initialize.Invoke(Activator.CreateInstance(battle), null);

            Assert.Equal(1, writerPrefixCalls);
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

    private static void WriterPrefix() => writerPrefixCalls++;
}
