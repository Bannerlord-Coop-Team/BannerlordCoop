using Coop.Api;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using ProtoBuf;
using System.Collections.Immutable;
using Xunit;

namespace Coop.Api.Analyzers.Tests;

/// <summary>
/// Compiles addon source against the real Coop.Api, protobuf-net and Harmony assemblies and runs one analyzer over it.
/// </summary>
internal static class AnalyzerRunner
{
    private static readonly MetadataReference[] References = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Concat(new[]
        {
            typeof(CoopAddon).Assembly.Location,
            typeof(ProtoContractAttribute).Assembly.Location,
            typeof(HarmonyPatch).Assembly.Location,
        })
        .Distinct()
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .ToArray();

    /// <summary>The analyzer's diagnostics for <paramref name="source"/>, which must otherwise compile unless <paramref name="allowErrors"/>.</summary>
    public static async Task<ImmutableArray<Diagnostic>> RunAsync(DiagnosticAnalyzer analyzer, string source, bool allowErrors = false)
    {
        var compilation = CSharpCompilation.Create(
            "AddonUnderTest",
            new[] { CSharpSyntaxTree.ParseText(source) },
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // A typo in the test source would otherwise read as the analyzer staying quiet.
        if (!allowErrors) Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        return await compilation.WithAnalyzers(ImmutableArray.Create(analyzer)).GetAnalyzerDiagnosticsAsync();
    }
}
