using Autofac;
using Common.Commands;
using Common.Messaging;
using Common.Util;
using GameInterface.AutoSync;
using GameInterface.Registry.Auto;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers one optional assembly's handlers, game abstractions, auto registries, auto syncs and coop commands, and
/// applies its patch category. Used for optional assemblies such as Coop.Naval.
/// </summary>
public class AddonTypesModule : Autofac.Module
{
    private readonly Assembly assembly;
    private readonly string patchCategory;

    public AddonTypesModule(Assembly assembly, string patchCategory)
    {
        this.assembly = assembly;
        this.patchCategory = patchCategory;
    }

    protected override void Load(ContainerBuilder builder)
    {
        builder.RegisterInstance(new HarmonyPatchCategoryRegistration(assembly, patchCategory));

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
                throw new InvalidOperationException($"{type} must inherit " +
                    $"from an interface that inherits from {nameof(IGameAbstraction)}");
            }

            builder.RegisterType(type).As(interfaceToRegister).SingleInstance();
        }

        // RegistryModule only scans GameInterface, so the assembly's registries are registered here
        foreach (var type in GetConcreteTypes<object>().Where(IsAutoRegistry))
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        // AutoSyncModule only scans GameInterface, and these must activate before AutoSyncPatcher builds
        foreach (var type in GetConcreteTypes<IAutoSync>())
        {
            builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
        }

        foreach (var type in GetConcreteTypes<ICoopCommand>())
        {
            builder.RegisterType(type).As<ICoopCommand>().InstancePerDependency();
        }
    }

    private static bool IsAutoRegistry(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAutoRegistry<>));

    private IEnumerable<Type> GetConcreteTypes<T>() =>
        assembly.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && t.IsConcrete());
}
