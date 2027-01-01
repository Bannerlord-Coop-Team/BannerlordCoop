using Autofac;
using Coop.Naval.AdvancedStarts;
using Coop.Naval.CoopSession.Interfaces;
using Coop.Naval.Models;
using Coop.Naval.PortScreen;
using GameInterface;
using GameInterface.Services.AdvancedStart;
using GameInterface.Services;
using GameInterface.Services.Modules;
using GameInterface.Services.NavalDLC;
using System;
using System.Linq;

namespace Coop.Naval;

/// <summary>
/// Registers the War Sails campaign services and this assembly's patches.
/// </summary>
public class CoopNavalModule : OptionalAssemblyModule
{
    public CoopNavalModule()
        : base(typeof(CoopNavalModule).Assembly)
    {
    }

    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY));
        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_GAME_STARTED_CATEGORY));

        foreach (var type in GetConcreteTypes<IGameAbstraction>())
        {
            var interfaceToRegister = type.GetInterfaces().SingleOrDefault(
                i => typeof(IGameAbstraction).IsAssignableFrom(i) &&
                i != typeof(IGameAbstraction));

            if (interfaceToRegister == null)
                throw new InvalidOperationException($"{type} must inherit from an interface that inherits from {nameof(IGameAbstraction)}");

            builder.RegisterType(type).As(interfaceToRegister).SingleInstance();
        }

        builder.RegisterType<PortTransactionPricer>().As<IPortTransactionPricer>().InstancePerDependency();
        builder.RegisterType<MainHeroFigureheadsScope>().As<IMainHeroFigureheadsScope>().InstancePerDependency();
        builder.RegisterType<LeftoverShipDistributor>().As<ILeftoverShipDistributor>().InstancePerDependency();
        foreach (var startType in NavalAdvancedStartType.All)
            builder.RegisterInstance(startType).As<IAdvancedStartType>();
        foreach (var type in GetConcreteTypes<IAdvancedStartModifier>())
        {
            builder.RegisterType(type).As<IAdvancedStartModifier>().InstancePerDependency();
        }
    }
}
