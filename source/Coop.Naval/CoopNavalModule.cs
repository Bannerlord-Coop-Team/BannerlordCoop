using Autofac;
using Common.Util;
using Coop.Naval.CoopSession.Interfaces;
using Coop.Naval.Models;
using Coop.Naval.PortScreen;
using GameInterface;
using GameInterface.Services;
using GameInterface.Services.Modules;
using GameInterface.Services.NavalDLC;
using System;
using System.Linq;

namespace Coop.Naval;

/// <summary>
/// Registers the War Sails campaign services and this assembly's patches.
/// </summary>
public class CoopNavalModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        builder.RegisterModule(new OptionalAssemblyModule(typeof(CoopNavalModule).Assembly));
        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY));

        foreach (var type in typeof(CoopNavalModule).Assembly.GetTypes().Where(t => typeof(IGameAbstraction).IsAssignableFrom(t) && t.IsConcrete()))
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
    }
}
