using Autofac;
#if DEBUG
using Common.LiveTesting;
using System;
#endif

namespace GameInterface.Services.UI;

public sealed class LinkOpenerModule : Module
{
    private readonly bool isLiveTestRun;

    public LinkOpenerModule()
    {
#if DEBUG
        isLiveTestRun = LiveTestProtocol.GetRunToken(Environment.GetCommandLineArgs()) != null;
#endif
    }

    internal LinkOpenerModule(bool isLiveTestRun)
    {
        this.isLiveTestRun = isLiveTestRun;
    }

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<LinkOpener>().As<ILinkOpener>()
            .WithParameter(TypedParameter.From(isLiveTestRun))
            .InstancePerLifetimeScope();
    }
}
