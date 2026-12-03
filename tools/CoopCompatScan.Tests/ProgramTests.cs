using System.Security.Cryptography;
using System.Text.Json;

namespace CoopCompatScan.Tests;

/// <summary>The command line prints one JSON report, and says on the error stream what it couldn't read or run.</summary>
public sealed class ProgramTests : IDisposable
{
    private readonly TempModules modules = new();
    private readonly StringWriter output = new();
    private readonly StringWriter errors = new();

    [Fact]
    public void ScanListsTheDllsOfBothBinsAndTheDeclaredDllsThatAreMissing()
    {
        var module = modules.Module("Example", "Example.dll", @"vendor\Missing.dll");
        var client = TempModules.Bin(module, TempModules.Client);
        var server = TempModules.Bin(module, TempModules.Server);
        TempModules.CopyFixtures(client, "EXAMPLE.DLL");
        File.WriteAllBytes(Path.Combine(client, "Native.dll"), TestImages.Native());
        File.WriteAllBytes(Path.Combine(server, "Override.dll"), TestImages.FieldAsOverride());
        File.WriteAllBytes(Path.Combine(server, "Split.dll"), TestImages.SplitAssembly());
        File.WriteAllText(Path.Combine(server, "Truncated.dll"), "not a DLL");

        var exitCode = Program.Run(new[] { "scan", module }, output, errors);

        Assert.Equal(0, exitCode);
        Assert.Empty(errors.ToString());
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("Coop").ValueKind);
        var result = Assert.Single(json.RootElement.GetProperty("Modules").EnumerateArray());
        Assert.Equal("Example", result.GetProperty("Module").GetProperty("Id").GetString());
        Assert.Equal("Missing.dll", Assert.Single(result.GetProperty("MissingDlls").EnumerateArray()).GetString());
        Assert.Collection(result.GetProperty("Assemblies").EnumerateArray(),
            dll => Assert.Null(AssertDll(dll, client, "EXAMPLE.DLL", "Managed")),
            dll => Assert.Null(AssertDll(dll, client, "Native.dll", "Native")),
            dll => Assert.NotEmpty(AssertDll(dll, server, "Override.dll", "Unreadable")!),
            dll => Assert.Contains("module files", AssertDll(dll, server, "Split.dll", "Unreadable")),
            dll => Assert.NotEmpty(AssertDll(dll, server, "Truncated.dll", "Unreadable")!));
    }

    [Fact]
    public void ScanWithCoopAddsTheMethodsCoopPatches()
    {
        var coop = modules.Module("Coop");
        TempModules.CopyFixtures(TempModules.Bin(coop, TempModules.Client), "Coop.dll");

        var exitCode = Program.Run(new[] { "scan", coop, "--coop", coop }, output, errors);

        Assert.Equal(0, exitCode);
        Assert.Empty(errors.ToString());
        using var json = JsonDocument.Parse(output.ToString());
        var catalogue = json.RootElement.GetProperty("Coop");
        Assert.Equal("v1.2.3", catalogue.GetProperty("Version").GetString());
        var targets = catalogue.GetProperty("Targets").EnumerateArray().Select(target => target.GetString());
        Assert.Contains("CoopCompatScan.Tests.Fixtures.Game::Update", targets);
    }

    [Fact]
    public void ModuleFolderThatCannotBeReadIsReportedAndTheNextModuleIsStillScanned()
    {
        var absent = Path.Combine(modules.Root, "Absent");
        var valid = modules.Module("Valid");

        var exitCode = Program.Run(new[] { "scan", absent, valid }, output, errors);

        Assert.Equal(1, exitCode);
        Assert.StartsWith(absent, errors.ToString());
        AssertOnlyModule("Valid");
    }

    [Fact]
    public void CoopFolderThatCannotBeReadIsReportedAndTheModulesAreStillScanned()
    {
        var withoutBins = modules.Module("Valid");

        var exitCode = Program.Run(new[] { "scan", withoutBins, "--coop", withoutBins }, output, errors);

        Assert.Equal(1, exitCode);
        Assert.Contains("No bin folders in the Coop module", errors.ToString());
        AssertOnlyModule("Valid");
    }

    [Theory]
    [InlineData("Usage:")]
    [InlineData("Usage:", "list", "Module")]
    [InlineData("Usage:", "scan", "--coop", "Coop")]
    [InlineData("Unknown option --verbose", "scan", "Module", "--verbose")]
    [InlineData("--coop needs a folder", "scan", "Module", "--coop")]
    [InlineData("--coop is given more than once", "scan", "Module", "--coop", "A", "--coop", "B")]
    [InlineData("--game is only read together with --coop", "scan", "Module", "--game", "Game")]
    public void CommandLineThatCannotBeRunSaysWhy(string expectedError, params string[] args)
    {
        var exitCode = Program.Run(args, output, errors);

        Assert.Equal(2, exitCode);
        Assert.StartsWith(expectedError, errors.ToString());
        Assert.Empty(output.ToString());
    }

    public void Dispose() => modules.Dispose();

    private void AssertOnlyModule(string id)
    {
        using var json = JsonDocument.Parse(output.ToString());
        var result = Assert.Single(json.RootElement.GetProperty("Modules").EnumerateArray());
        Assert.Equal(id, result.GetProperty("Module").GetProperty("Id").GetString());
    }

    /// <summary>Checks one DLL entry of the report against the file in its bin folder, and gives back its error text.</summary>
    private static string? AssertDll(JsonElement dll, string bin, string name, string kind)
    {
        Assert.Equal(Path.GetFileName(bin), dll.GetProperty("Bin").GetString());
        Assert.Equal(name, dll.GetProperty("Name").GetString());
        Assert.Equal(kind, dll.GetProperty("Kind").GetString());
        var fileHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(bin, name))));
        Assert.Equal(fileHash, dll.GetProperty("Sha256").GetString());
        return dll.GetProperty("Error").GetString();
    }
}
