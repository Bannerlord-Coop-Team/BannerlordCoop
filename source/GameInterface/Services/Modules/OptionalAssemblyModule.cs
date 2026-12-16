using Autofac;
using Common.Util;
using Coop.Api.AutoSync;
using Coop.Api.Commands;
using Coop.Api.Messaging;
using GameInterface.Registry;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Modules;

/// <summary>
/// Registers one optional assembly's handlers, auto registries, auto syncs and coop commands.
/// RegistryModule skips Coop.Naval by name, so a new optional assembly with auto registries needs the same there.
/// </summary>
public class OptionalAssemblyModule : Autofac.Module
{
    private readonly Assembly assembly;

    public OptionalAssemblyModule(Assembly assembly)
    {
        this.assembly = assembly;
    }

    protected override void Load(ContainerBuilder builder)
    {
        foreach (var type in GetConcreteTypes<IHandler>())
        {
            RegisterActivated(builder, type);
        }

        foreach (var type in GetConcreteTypes<object>().Where(RegistryModule.IsAutoRegistry))
        {
            RegisterActivated(builder, type);
        }

        foreach (var type in GetConcreteTypes<IAutoSync>())
        {
            RegisterActivated(builder, type);
        }

        foreach (var type in GetConcreteTypes<ICoopCommand>())
        {
            RegisterCommand(builder, type);
        }
    }

    /// <summary>
    /// Registers a type that does its work when it's created. Handlers subscribe, registries join the factory and auto
    /// syncs add their members, so each is created as the container is built, before AutoSyncPatcher builds.
    /// </summary>
    protected virtual void RegisterActivated(ContainerBuilder builder, Type type)
    {
        builder.RegisterType(type).AsSelf().SingleInstance().AutoActivate();
    }

    protected virtual void RegisterCommand(ContainerBuilder builder, Type type)
    {
        builder.RegisterType(type).As<ICoopCommand>().InstancePerDependency();
    }

    protected IEnumerable<Type> GetConcreteTypes<T>() =>
        assembly.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && t.IsConcrete());
}
