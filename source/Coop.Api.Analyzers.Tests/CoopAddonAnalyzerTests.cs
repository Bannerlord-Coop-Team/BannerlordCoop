using Xunit;

namespace Coop.Api.Analyzers.Tests;

public class CoopAddonAnalyzerTests
{
    private const string Source = @"
using Coop.Api;

public class ImplicitConstructorAddon : CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
}

public class ConstructorWithArgumentAddon : CoopAddon
{
    public ConstructorWithArgumentAddon(int value) { }
    public override int ApiVersion => CurrentApiVersion;
}

public class PrivateConstructorAddon : CoopAddon
{
    private PrivateConstructorAddon() { }
    public override int ApiVersion => CurrentApiVersion;
}

public abstract class BaseAddon : CoopAddon
{
    protected BaseAddon(int value) { }
}";

    [Fact]
    public async Task AddonWithoutPublicParameterlessConstructor_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new AddonConstructorAnalyzer(), Source);

        Assert.All(diagnostics, diagnostic => Assert.Equal(AddonConstructorAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[] { "ConstructorWithArgumentAddon", "PrivateConstructorAddon" },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }

    [Fact]
    public async Task AddonInAssemblyNotEndingInCoopAddon_IsReported()
    {
        var diagnostics = await AnalyzerRunner.RunAsync(new AddonAssemblyNameAnalyzer(), Source, assemblyName: "PingMod");

        Assert.All(diagnostics, diagnostic => Assert.Equal(AddonAssemblyNameAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(
            new[] { "ImplicitConstructorAddon", "ConstructorWithArgumentAddon", "PrivateConstructorAddon" },
            diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)));
    }

    [Fact]
    public async Task AddonInCoopAddonAssembly_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync(new AddonAssemblyNameAnalyzer(), Source, assemblyName: "PingMod.CoopAddon"));
    }
}
