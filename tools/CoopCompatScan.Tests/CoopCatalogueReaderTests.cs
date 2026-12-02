namespace CoopCompatScan.Tests;

/// <summary>The catalogue is built from the DLLs of a Coop module folder and, when given, a game install.</summary>
public sealed class CoopCatalogueReaderTests : IDisposable
{
    private const string Update = "CoopCompatScan.Tests.Fixtures.Game::Update";
    private const string SpeedSetter = "CoopCompatScan.Tests.Fixtures.Game::set_Speed";
    private const string SpeedSetterPatch = "CoopCompatScan.Tests.Fixtures.SetterByMethodType::Postfix";

    private readonly TempModules modules = new();
    private readonly CoopCatalogueReader reader = new(new ModuleBins(), new AssemblyReader(), new HarmonyPatchReader());

    [Fact]
    public void DllShippedInBothBinsIsScannedOnce()
    {
        var clientOnly = modules.Module("ClientOnly");
        TempModules.CopyFixtures(TempModules.Bin(clientOnly, TempModules.Client), "Coop.dll");
        var bothBins = modules.Module("BothBins");
        TempModules.CopyFixtures(TempModules.Bin(bothBins, TempModules.Client), "Coop.dll");
        TempModules.CopyFixtures(TempModules.Bin(bothBins, TempModules.Server), "Coop.dll");

        var once = reader.Read(clientOnly, gameFolder: null);
        var twice = reader.Read(bothBins, gameFolder: null);

        Assert.Contains(Update, twice.Targets);
        Assert.Equal(once.Targets, twice.Targets);
        Assert.Equal(once.UnresolvedPatches, twice.UnresolvedPatches);
    }

    [Fact]
    public void GameInstallSuppliesWhatPatchAttributesNeedToBeRead()
    {
        var coop = modules.Module("Coop");
        TempModules.CopyFixtures(TempModules.Bin(coop, TempModules.Client), "Coop.dll");
        // Harmony ships in a module of the game install, and its MethodType enum sizes the attribute's arguments.
        var harmonyModule = Path.Combine(modules.Root, "Game", "Modules", "Bannerlord.Harmony");
        File.Copy(typeof(HarmonyLib.Harmony).Assembly.Location, Path.Combine(TempModules.Bin(harmonyModule, TempModules.Client), "0Harmony.dll"));
        var openWithoutHarmony = new OpenMethod(TempModules.Client, "Coop.dll", SpeedSetterPatch);

        var withoutGame = reader.Read(coop, gameFolder: null);
        var withGame = reader.Read(coop, Path.Combine(modules.Root, "Game"));

        Assert.DoesNotContain(SpeedSetter, withoutGame.Targets);
        Assert.Contains(openWithoutHarmony, withoutGame.UnresolvedPatches);
        Assert.Contains(SpeedSetter, withGame.Targets);
        Assert.DoesNotContain(openWithoutHarmony, withGame.UnresolvedPatches);
    }

    [Fact]
    public void DllThatCannotBeReadIsListedNextToTheTargetsOfTheRest()
    {
        var coop = modules.Module("Coop");
        var bin = TempModules.Bin(coop, TempModules.Client);
        TempModules.CopyFixtures(bin, "Coop.dll");
        File.WriteAllText(Path.Combine(bin, "Truncated.dll"), "not a DLL");

        var catalogue = reader.Read(coop, gameFolder: null);

        var unreadable = Assert.Single(catalogue.UnreadableDlls);
        Assert.Equal((TempModules.Client, "Truncated.dll"), (unreadable.Bin, unreadable.Name));
        Assert.False(string.IsNullOrEmpty(unreadable.Error));
        Assert.Contains(Update, catalogue.Targets);
    }

    public void Dispose() => modules.Dispose();
}
