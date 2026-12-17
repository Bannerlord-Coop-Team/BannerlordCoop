using Autofac;
using Common.Commands;
using Common.Messaging;
using Common.Util;
using Coop.Naval.AdvancedStarts;
using Coop.Naval.CoopSession.Interfaces;
using Coop.Naval.Models;
using Coop.Naval.PortScreen;
using GameInterface;
using GameInterface.AutoSync;
using GameInterface.Services.AdvancedStart;
using GameInterface.Registry.Auto;
using GameInterface.Services;
using GameInterface.Services.NavalDLC;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Coop.Naval;

public class CoopNavalModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_NAVAL_CATEGORY));
        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(typeof(CoopNavalModule).Assembly, GameInterface.GameInterface.HARMONY_GAME_STARTED_CATEGORY));

        foreach (var type in GetConcreteTypes<IHandler>())
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        foreach (var type in GetConcreteTypes<IGameAbstraction>())
        {
            var interfaceToRegister = type.GetInterfaces().SingleOrDefault(
                i => typeof(IGameAbstraction).IsAssignableFrom(i) &&
                i != typeof(IGameAbstraction));

            if (interfaceToRegister == null)
            {
                throw new InvalidOperationException($"{type} must have inherit " +
                    $"from an interface that inherits from {nameof(IGameAbstraction)}");
            }

            builder.RegisterType(type).As(interfaceToRegister).SingleInstance();
        }

        // RegistryModule skips this assembly so the registries are only registered with the services they need
        foreach (var type in GetConcreteTypes<object>().Where(IsAutoRegistry))
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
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

        // AutoSyncModule only scans GameInterface, and these must activate before AutoSyncPatcher builds
        foreach (var type in GetConcreteTypes<IAutoSync>())
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        // Load coop commands within Coop.Naval
        foreach (var type in GetConcreteTypes<ICoopCommand>())
        {
            builder.RegisterType(type).As<ICoopCommand>().InstancePerDependency();
        }
    }

    private static bool IsAutoRegistry(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAutoRegistry<>));

    private static IEnumerable<Type> GetConcreteTypes<T>() =>
        typeof(CoopNavalModule).Assembly.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && t.IsConcrete());
}
