using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class AddonPatchCategoryAnalyzerTests
{
    private const string Patches = @"
using Coop.Api;
using HarmonyLib;

[HarmonyPatch]
[HarmonyPatchCategory(CoopAddon.HarmonyPatchCategory)]
public class CategorizedPatches { }

[HarmonyPatch]
public class UncategorizedPatches { }
";

    private const string Addon = @"
public class SomeAddon : Coop.Api.CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
}";

    [Fact]
    public async Task PatchWithoutCategory_InAddon_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new AddonPatchCategoryAnalyzer(), Patches + Addon);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(AddonPatchCategoryAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("UncategorizedPatches", diagnostic.GetMessage());
    }
}
