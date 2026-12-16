using Autofac;
using Common.Logging;
using Coop.Api;
using Coop.Api.Commands;
using GameInterface.Services.Addons.Api;
using GameInterface.Services.Addons.Commands;
using Serilog;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers the coop addon every active module ships, and the Coop.Api services addons use, so mods can add their own co-op support.
/// Every session registers the same module, since loaded addons and their patches stay for the whole process.
/// </summary>
public class AddonAssemblyModule : Autofac.Module
{
    private static readonly ILogger Logger = LogManager.GetLogger<AddonAssemblyModule>();

    private readonly ICoopAddonLoader addonLoader;
    private readonly Dictionary<Assembly, IReadOnlyList<string>> patchFailures = new Dictionary<Assembly, IReadOnlyList<string>>();

    public AddonAssemblyModule()
        : this(new CoopAddonLoader())
    {
        ConnectCoopApi();
    }

    internal AddonAssemblyModule(ICoopAddonLoader addonLoader)
    {
        this.addonLoader = addonLoader;
    }

    // Addon patches are static, so they resolve services through CoopServices from whichever session is active.
    internal void ConnectCoopApi()
    {
        CoopServices.SetResolver(type => ContainerProvider.TryGetContainer(out var scope) ? scope.ResolveOptional(type) : null);
        CoopLogManager.SetFactory(type => new CoopLogger(type, addonLoader.GetModuleId(type.Assembly)));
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

        var (addons, skipped) = addonLoader.LoadAddons();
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
                Logger.Error(e, "Skipping coop addon {Addon}, its Register threw", addon.GetType().FullName);
                loadedAddons.AddSkipped(assembly, $"{addon.GetType().FullName}.Register threw {e.Message}");
                continue;
            }

            builder.RegisterModule(new AddonTypesModule(assembly));
            builder.RegisterInstance(new AddonPatchRegistration(assembly, loadedAddons, patchFailures));
            registrar.ApplyTo(builder);
            loadedAddons.AddRegistered(assembly);
        }

        builder.RegisterInstance(loadedAddons).As<ILoadedCoopAddons>();
        builder.RegisterType<AddonListCommand>().As<ICoopCommand>().InstancePerDependency();
    }
}
