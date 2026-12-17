using Autofac;
using Coop.Api;
using Coop.Api.Commands;
using GameInterface.Services.Addons.Api;
using GameInterface.Services.Addons.Commands;
using System;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers a session's coop addons from the process's <see cref="ICoopAddonHost"/>, and the Coop.Api services addons use,
/// so mods can add their own co-op support.
/// </summary>
public class AddonAssemblyModule : Autofac.Module
{
    private readonly ICoopAddonHost addonHost;

    public AddonAssemblyModule(ICoopAddonHost addonHost)
    {
        this.addonHost = addonHost;
    }

    protected override void Load(ContainerBuilder builder)
    {
        // Only wrappers without dependencies are single instances, since the server's INetwork is per lifetime scope.
        builder.RegisterType<CoopNetwork>().As<ICoopNetwork>().InstancePerDependency();
        builder.RegisterType<CoopObjects>().As<ICoopObjects>().InstancePerDependency();
        builder.RegisterType<CoopGameThread>().As<ICoopGameThread>().SingleInstance();
        builder.RegisterType<CoopRole>().As<ICoopRole>().SingleInstance();
        builder.RegisterType<CoopPatchPolicy>().As<ICoopPatchPolicy>().SingleInstance();
        builder.RegisterType<CoopPlayers>().As<ICoopPlayers>().InstancePerDependency();
        builder.RegisterType<CoopChat>().As<ICoopChat>().InstancePerDependency();

        var (addons, skipped) = addonHost.LoadAddons();
        var loadedAddons = new LoadedCoopAddons(skipped);
        foreach (var addon in addons)
        {
            var assembly = addon.GetType().Assembly;
            var registrar = new AutofacAddonRegistrar();
            try
            {
                addon.Register(registrar);
            }
            catch (Exception e)
            {
                loadedAddons.AddFailure(assembly, $"{addon.GetType().FullName}.Register", e);
                continue;
            }

            builder.RegisterModule(new AddonTypesModule(assembly, loadedAddons));
            builder.RegisterInstance(new AddonPatchRegistration(assembly, loadedAddons, addonHost));
            registrar.ApplyTo(builder);
            loadedAddons.AddRegistered(assembly);
        }

        builder.RegisterInstance(loadedAddons).As<ILoadedCoopAddons>();
        builder.RegisterType<AddonListCommand>().As<ICoopCommand>().InstancePerDependency();
    }
}
