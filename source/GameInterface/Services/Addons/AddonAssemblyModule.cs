using Autofac;
using Common.Logging;
using Coop.Api;
using GameInterface.Services.Addons.Api;
using Serilog;
using System;
using System.Collections.Generic;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers the coop addon every active module ships, and the Coop.Api services addons use, so mods can add their own co-op support.
/// </summary>
public class AddonAssemblyModule : Module
{
    private static readonly ILogger Logger = LogManager.GetLogger<AddonAssemblyModule>();

    private readonly ICoopAddonLoader addonLoader;

    public AddonAssemblyModule()
        : this(new CoopAddonLoader())
    {
    }

    internal AddonAssemblyModule(ICoopAddonLoader addonLoader)
    {
        this.addonLoader = addonLoader;
    }

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<CoopNetwork>().As<ICoopNetwork>().InstancePerDependency();
        builder.RegisterType<CoopObjects>().As<ICoopObjects>().InstancePerDependency();
        builder.RegisterType<CoopGameThread>().As<ICoopGameThread>().InstancePerDependency();
        builder.RegisterType<CoopRole>().As<ICoopRole>().InstancePerDependency();
        builder.RegisterType<CoopPatchPolicy>().As<ICoopPatchPolicy>().InstancePerDependency();
        builder.RegisterType<CoopPlayers>().As<ICoopPlayers>().InstancePerDependency();
        builder.RegisterType<CoopChat>().As<ICoopChat>().InstancePerDependency();

        // Addon patches are static, so they resolve these through CoopServices from whichever session is active.
        CoopServices.SetResolver(type =>
            ContainerProvider.TryGetContainer(out var scope) && scope.TryResolve(type, out var service) ? service : null);
        CoopLogManager.SetFactory(type => new CoopLogger(type));

        var registered = new List<string>();
        foreach (var addon in addonLoader.LoadAddons())
        {
            var registrar = new AutofacAddonRegistrar();
            try
            {
                addon.Register(registrar);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Skipping coop addon {Addon}, its Register threw", addon.GetType().FullName);
                continue;
            }

            var assembly = addon.GetType().Assembly;
            builder.RegisterModule(new AddonTypesModule(assembly, addon.PatchCategory, skipFailures: true));
            registrar.ApplyTo(builder);
            registered.Add($"{assembly.GetName().Name} {assembly.GetName().Version}");
        }

        foreach (var manifest in addonLoader.LoadManifests())
        {
            builder.RegisterModule(new AddonManifestModule(manifest));
            registered.Add($"{manifest.Name} {CoopAddonManifest.FileName}");
        }

        builder.RegisterInstance(new LoadedCoopAddons(registered)).As<ILoadedCoopAddons>();
    }
}
