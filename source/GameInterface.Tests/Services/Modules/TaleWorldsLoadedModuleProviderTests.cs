using GameInterface.Services.Modules;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.Modules;

/// <summary>Tests where <see cref="TaleWorldsLoadedModuleProvider"/> expects the game to load each declared DLL from.</summary>
public class TaleWorldsLoadedModuleProviderTests
{
    [Fact]
    public void GameBinFallbackPaths_ListsOnlyDeclaredDllsMissingFromTheModuleBin()
    {
        var moduleBin = Path.Combine(Path.GetTempPath(), "SomeMod", "bin");
        var gameBin = Path.Combine(Path.GetTempPath(), "GameBin") + Path.DirectorySeparatorChar;
        var localCopy = Path.Combine(moduleBin, "Local.dll");

        var paths = TaleWorldsLoadedModuleProvider.GameBinFallbackPaths(
            moduleBin, new[] { "Local.dll", "Shared.dll", "", " " }, gameBin, path => path == localCopy);

        Assert.Equal(new[] { Path.Combine(gameBin, "Shared.dll") }, paths);
    }

    [Fact]
    public void GameBinFallbackPaths_SkipsADeclarationThatIsNotAValidPath()
    {
        var gameBin = Path.Combine(Path.GetTempPath(), "GameBin") + Path.DirectorySeparatorChar;

        var paths = TaleWorldsLoadedModuleProvider.GameBinFallbackPaths(
            Path.GetTempPath(), new[] { "Bad\0.dll", "Good.dll" }, gameBin, _ => false);

        Assert.Equal(new[] { Path.Combine(gameBin, "Good.dll") }, paths);
    }
}
