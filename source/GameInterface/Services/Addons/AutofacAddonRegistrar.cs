using Autofac;
using Coop.Api;

namespace GameInterface.Services.Addons;

/// <summary>Registers an addon's own services into the session container it is being built into.</summary>
internal class AutofacAddonRegistrar : ICoopAddonRegistrar
{
    private readonly ContainerBuilder builder;

    public AutofacAddonRegistrar(ContainerBuilder builder)
    {
        this.builder = builder;
    }

    public void RegisterTransient<TService, TImplementation>() where TImplementation : class, TService
    {
        builder.RegisterType<TImplementation>().As<TService>().InstancePerDependency();
    }

    public void RegisterSingleton<TService, TImplementation>() where TImplementation : class, TService
    {
        builder.RegisterType<TImplementation>().As<TService>().SingleInstance();
    }
}
