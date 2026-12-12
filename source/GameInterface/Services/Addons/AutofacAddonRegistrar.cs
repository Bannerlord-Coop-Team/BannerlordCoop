using Autofac;
using Coop.Api;
using System;
using System.Collections.Generic;

namespace GameInterface.Services.Addons;

/// <summary>
/// Collects an addon's own services, so they only reach the session container once its
/// <see cref="CoopAddon.Register"/> finished without throwing.
/// </summary>
internal class AutofacAddonRegistrar : ICoopAddonRegistrar
{
    private readonly List<Action<ContainerBuilder>> registrations = new List<Action<ContainerBuilder>>();

    public void RegisterTransient<TService, TImplementation>() where TImplementation : class, TService
    {
        registrations.Add(builder => builder.RegisterType<TImplementation>().As<TService>().InstancePerDependency());
    }

    public void RegisterSingleton<TService, TImplementation>() where TImplementation : class, TService
    {
        registrations.Add(builder => builder.RegisterType<TImplementation>().As<TService>().SingleInstance());
    }

    public void ApplyTo(ContainerBuilder builder)
    {
        foreach (var registration in registrations)
        {
            registration(builder);
        }
    }
}
