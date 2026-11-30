using GameInterface.Services.UI.MainMenuNotices;
using System;
using Xunit;

namespace GameInterface.Tests.Services.UI;

public class MainMenuNoticesModuleTests
{
    [Theory]
    [InlineData("https://preview.example.com/notices/notices.json")]
    [InlineData("http://127.0.0.1:8123/notices/notices.json")]
    public void Constructor_DebugPreviewUsesItsOwnCache(string previewUrl)
    {
        var module = new MainMenuNoticesModule(new[] { "/CoopNoticesUrl", previewUrl }, allowManifestOverride: true);

        Assert.Equal(new Uri(previewUrl), module.ManifestUrl);
        Assert.Equal("Configs/BannerlordCoop/NoticesDebug", module.CacheFolderPath);
    }

    [Theory]
    [InlineData("http://preview.example.com/notices/notices.json")]
    [InlineData("/notices/notices.json")]
    [InlineData("https://bannerlordcoop.com/notices/notices.json")]
    public void Constructor_UsesProductionCacheForUnsupportedOrProductionOverrides(string overrideUrl)
    {
        var module = new MainMenuNoticesModule(new[] { "/coopnoticesurl", overrideUrl }, allowManifestOverride: true);

        Assert.Equal(new Uri("https://bannerlordcoop.com/notices/notices.json"), module.ManifestUrl);
        Assert.Equal("Configs/BannerlordCoop/Notices", module.CacheFolderPath);
    }

#if !DEBUG
    [Fact]
    public void Constructor_ReleaseBuildIgnoresManifestOverrides()
    {
        var module = new MainMenuNoticesModule(new[] { "/coopnoticesurl", "https://preview.example.com/notices/notices.json" });

        Assert.Equal(new Uri("https://bannerlordcoop.com/notices/notices.json"), module.ManifestUrl);
        Assert.Equal("Configs/BannerlordCoop/Notices", module.CacheFolderPath);
    }
#endif
}
