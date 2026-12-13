using Autofac;

namespace GameInterface.Services.UI;

/// <summary>Registers the browser opener, or a capturing opener for a Debug live-test run.</summary>
public sealed class LinkOpenerModule : Module
{
#if DEBUG
    private readonly bool isLiveTestRun;
#endif

    public LinkOpenerModule(bool isLiveTestRun)
    {
#if DEBUG
        this.isLiveTestRun = isLiveTestRun;
#endif
    }

    protected override void Load(ContainerBuilder builder)
    {
#if DEBUG
        if (isLiveTestRun)
        {
            builder.RegisterType<LiveTestLinkOpener>().As<ILinkOpener>().SingleInstance();
            return;
        }
#endif
        builder.RegisterType<LinkOpener>().As<ILinkOpener>().SingleInstance();
    }
}
