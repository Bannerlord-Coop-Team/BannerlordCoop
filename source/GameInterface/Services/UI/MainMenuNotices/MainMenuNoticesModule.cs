using Autofac;
using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// Main menu notices services. Built into the client's own container, because no session container exists
/// at the main menu.
/// </summary>
public sealed class MainMenuNoticesModule : Module
{
    private static readonly ILogger Logger = LogManager.GetLogger<MainMenuNoticesModule>();
    private static readonly Uri DefaultManifestUrl = new Uri("https://bannerlordcoop.com/notices/notices.json");

    // Beside CoopOptionsStore's coop_options.json in the game's user folder.
    private const string DefaultCacheFolderPath = "Configs/BannerlordCoop/Notices";
#if DEBUG
    private const bool AllowManifestOverride = true;
#else
    private const bool AllowManifestOverride = false;
#endif

    public MainMenuNoticesModule(IReadOnlyList<string> args) : this(args, AllowManifestOverride)
    {
    }

    internal MainMenuNoticesModule(IReadOnlyList<string> args, bool allowManifestOverride)
    {
        var debugManifestUrl = allowManifestOverride ? GetDebugManifestUrl(args) : null;
        if (debugManifestUrl != null) Logger.Information("Main menu notices use the debug manifest {Url}", debugManifestUrl);

        ManifestUrl = debugManifestUrl ?? DefaultManifestUrl;
        // Preview manifests must never replace the cached production notices.
        CacheFolderPath = ManifestUrl == DefaultManifestUrl ? DefaultCacheFolderPath : DefaultCacheFolderPath + "Debug";
    }

    internal Uri ManifestUrl { get; }
    internal string CacheFolderPath { get; }

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<MainMenuNoticeManifestParser>().As<IMainMenuNoticeManifestParser>().InstancePerDependency();
        builder.RegisterType<MainMenuNoticeCache>().As<IMainMenuNoticeCache>()
            .WithParameter(TypedParameter.From(CacheFolderPath))
            .InstancePerDependency();
        builder.RegisterType<MainMenuNoticeDownloader>().As<IMainMenuNoticeDownloader>().SingleInstance();
        builder.RegisterType<MainMenuNoticeSource>().As<IMainMenuNoticeSource>()
            .WithParameter(TypedParameter.From(ManifestUrl))
            .SingleInstance();
        builder.RegisterType<MainMenuNoticesOverlay>().As<IMainMenuNoticesOverlay>().SingleInstance();
    }

    private static Uri GetDebugManifestUrl(IReadOnlyList<string> args)
    {
        for (var index = 0; index + 1 < args.Count; index++)
        {
            if (!string.Equals(args[index], "/coopnoticesurl", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(args[index + 1], UriKind.Absolute, out var url)) return null;

            // Allow plain http only when serving the website locally.
            if (url.Scheme == Uri.UriSchemeHttps) return url;
            if (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback) return url;
            return null;
        }

        return null;
    }
}
