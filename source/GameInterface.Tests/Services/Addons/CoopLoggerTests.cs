using GameInterface.Services.Addons.Api;
using System.IO;
using Xunit;

namespace GameInterface.Tests.Services.Addons;

public class CoopLoggerTests
{
    private static readonly string ModuleBin = Path.Combine(Path.GetTempPath(), "Modules", "PingMod", "bin", "Win64_Shipping_Client");

    [Theory]
    [InlineData("")]
    [InlineData("Addons")]
    public void ModuleNameOf_AddonInModuleBinOrItsSubfolder_IsTheModuleFolder(string subfolder)
    {
        string location = Path.Combine(ModuleBin, subfolder, "PingMod.CoopAddon.dll");

        Assert.Equal("PingMod", CoopLogger.ModuleNameOf(location, "PingMod.CoopAddon"));
    }

    [Fact]
    public void ModuleNameOf_NoBinFolderOrLocation_IsTheAssemblyName()
    {
        string location = Path.Combine(Path.GetTempPath(), "Loose", "PingMod.CoopAddon.dll");

        Assert.Equal("PingMod.CoopAddon", CoopLogger.ModuleNameOf(location, "PingMod.CoopAddon"));
        Assert.Equal("PingMod.CoopAddon", CoopLogger.ModuleNameOf(string.Empty, "PingMod.CoopAddon"));
    }
}
