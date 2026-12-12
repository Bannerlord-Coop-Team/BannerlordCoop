using Autofac;
using Coop.Naval.CoopSession.Interfaces;
using Coop.Naval.Models;
using Coop.Naval.PortScreen;
using GameInterface.Services.Addons;
using GameInterface.Services.NavalDLC;

namespace Coop.Naval;

/// <summary>
/// Registers the War Sails campaign services, scanning this assembly the same way co-op scans a mod's coop addon.
/// </summary>
public class CoopNavalModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        builder.RegisterModule(new AddonTypesModule(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY));
        builder.RegisterType<PortTransactionPricer>().As<IPortTransactionPricer>().InstancePerDependency();
        builder.RegisterType<MainHeroFigureheadsScope>().As<IMainHeroFigureheadsScope>().InstancePerDependency();
        builder.RegisterType<LeftoverShipDistributor>().As<ILeftoverShipDistributor>().InstancePerDependency();
    }
}
