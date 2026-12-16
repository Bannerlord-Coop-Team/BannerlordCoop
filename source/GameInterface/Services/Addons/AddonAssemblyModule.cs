using Autofac;
using Common.Logging;
using Coop.Api;
using Coop.Api.Commands;
using GameInterface.Services.Addons.Api;
using GameInterface.Services.Addons.Commands;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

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
        // Only wrappers without dependencies are single instances, since the server's INetwork is per lifetime scope.
        builder.RegisterType<CoopNetwork>().As<ICoopNetwork>().InstancePerDependency();
        builder.RegisterType<CoopObjects>().As<ICoopObjects>().InstancePerDependency();
        builder.RegisterType<CoopGameThread>().As<ICoopGameThread>().SingleInstance();
        builder.RegisterType<CoopRole>().As<ICoopRole>().SingleInstance();
        builder.RegisterType<CoopPatchPolicy>().As<ICoopPatchPolicy>().SingleInstance();
        builder.RegisterType<CoopPlayers>().As<ICoopPlayers>().InstancePerDependency();
        builder.RegisterType<CoopChat>().As<ICoopChat>().InstancePerDependency();

        // Addon patches are static, so they resolve these through CoopServices from whichever session is active.
        CoopServices.SetResolver(type =>
            ContainerProvider.TryGetContainer(out var scope) && scope.TryResolve(type, out var service) ? service : null);
        CoopLogManager.SetFactory(type => new CoopLogger(type, addonLoader.GetModuleId(type.Assembly)));

        var registered = new List<string>();
        var (addons, loaderSkipped) = addonLoader.LoadAddons();
        var skipped = loaderSkipped.ToList();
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
                skipped.Add((Path.GetFileName(assembly.Location), $"{addon.GetType().FullName}.Register threw {e.Message}"));
                continue;
            }

            builder.RegisterModule(new AddonTypesModule(assembly));
            builder.RegisterType<AddonPatchRegistration>().WithParameter(TypedParameter.From(assembly)).SingleInstance();
            registrar.ApplyTo(builder);
            registered.Add($"{assembly.GetName().Name} {assembly.GetName().Version}");
        }

        builder.RegisterInstance(new LoadedCoopAddons(registered, skipped)).As<ILoadedCoopAddons>();
        builder.RegisterType<AddonListCommand>().As<ICoopCommand>().InstancePerDependency();
    }
}
