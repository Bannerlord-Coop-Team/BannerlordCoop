using Autofac;
using Common.Util;
using GameInterface.Registry.Auto;
using System;
using System.Collections.Generic;
using System.Linq;

namespace GameInterface.Registry;
internal class RegistryModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterType<RegistryManager>().As<IRegistryManager>().SingleInstance().AutoActivate();
        builder.RegisterType<AutoRegistryFactory>().As<IAutoRegistryFactory>().SingleInstance().AutoActivate();

        foreach (var type in GetRegistries())
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        base.Load(builder);
    }

    // Whether a type is an auto registry, also used for GameInterface's naval-only types and for Coop.Naval and coop addons.
    internal static bool IsAutoRegistry(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAutoRegistry<>));

    // Coop.Naval and coop addons register their own through OptionalAssemblyModule. GameInterfaceModule registers
    // GameInterface's naval registries itself, behind its NavalDLC decision.
    private IEnumerable<Type> GetRegistries()
    {
        return typeof(RegistryModule).Assembly.GetTypes()
            .Where(t => t.IsConcrete() &&
                        !GameInterfaceModule.NavalOnlyTypes.Contains(t) &&
                        IsAutoRegistry(t));
    }
}