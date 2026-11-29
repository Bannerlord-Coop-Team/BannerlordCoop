using Autofac;
using System;

namespace GameInterface.Services.UI.MainMenuNotices;

/// <summary>
/// Main menu notices services. Built into the client's own container, because no session container exists
/// at the main menu.
/// </summary>
public sealed class MainMenuNoticesModule : Module
{
    private readonly Uri manifestUrl;

    public MainMenuNoticesModule(Uri manifestUrl)
    {
        this.manifestUrl = manifestUrl;
    }

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<MainMenuNoticeManifestParser>().As<IMainMenuNoticeManifestParser>().InstancePerDependency();
        builder.RegisterType<MainMenuNoticeCache>().As<IMainMenuNoticeCache>().InstancePerDependency();
        builder.RegisterType<MainMenuNoticeSource>().As<IMainMenuNoticeSource>()
            .WithParameter(TypedParameter.From(manifestUrl))
            .SingleInstance();
        builder.RegisterType<MainMenuNoticesPanel>().As<IMainMenuNoticesPanel>().SingleInstance();
    }
}
