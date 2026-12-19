using Autofac;
using GameInterface.Services.UI;
using GameInterface.Services.UI.MainMenuNotices;
using System;
using TaleWorlds.Library;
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

    [Fact]
    public void Container_ResolvesTheOverlayBeforeTheEngineFileHelperIsAvailable()
    {
        var builder = new ContainerBuilder();
        builder.RegisterModule(new LinkOpenerModule(isLiveTestRun: false));
        builder.RegisterModule(new MainMenuNoticesModule(
            new[] { "/coopnoticesurl", "http://127.0.0.1:8123/notices/notices.json" }, allowManifestOverride: true));
        using var container = builder.Build();
        container.Resolve<IMainMenuNoticesOverlay>();
        var cache = container.Resolve<IMainMenuNoticeCache>();
        var notice = new MainMenuNotice("vote", 1,
            new Uri("http://127.0.0.1:8123/notices/vote.png"), "Vote",
            new Uri("https://competition.taleworlds.com/auth/steam?vote=28"));

        var path = cache.GetImagePath(notice);

        Assert.Equal(PlatformFileType.User, path.FolderPath.Type);
        Assert.Equal("Configs/BannerlordCoop/NoticesDebug", path.FolderPath.Path);
        Assert.Equal("vote.png", path.FileName);
    }
}
