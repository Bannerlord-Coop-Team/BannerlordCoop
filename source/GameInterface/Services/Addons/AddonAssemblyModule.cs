using Autofac;
using Coop.Api;
using GameInterface.Services.Addons.Api;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers the coop addon every active module ships, and the Coop.Api services addons use, so mods can add their own co-op support.
/// </summary>
public class AddonAssemblyModule : Module
{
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

        // Addon patches are static, so they resolve these through CoopServices from whichever session is active.
        CoopServices.SetResolver(type =>
            ContainerProvider.TryGetContainer(out var scope) && scope.TryResolve(type, out var service) ? service : null);

        var registrar = new AutofacAddonRegistrar(builder);
        foreach (var addon in addonLoader.LoadAddons())
        {
            builder.RegisterModule(new AddonTypesModule(addon.GetType().Assembly, addon.PatchCategory));
            addon.Register(registrar);
        }
    }
}
