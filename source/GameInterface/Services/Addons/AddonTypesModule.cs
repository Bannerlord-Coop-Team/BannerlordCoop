using Autofac;
using Common.Commands;
using Common.Logging;
using Coop.Api;
using Coop.Api.Commands;
using GameInterface.AutoSync;
using GameInterface.Services.Modules;
using Serilog;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers one coop addon's types. One that fails to be created or disposed is logged instead of stopping co-op.
/// </summary>
internal class AddonTypesModule : OptionalAssemblyModule
{
    private static readonly ILogger Logger = LogManager.GetLogger<AddonTypesModule>();

    private readonly Assembly assembly;

    // Each type to create once the container is built, and the addon's class to name if that fails.
    private readonly List<(Type Service, Type AddonType)> activatedTypes = new List<(Type, Type)>();

    public AddonTypesModule(Assembly assembly)
        : base(assembly)
    {
        this.assembly = assembly;
    }

    protected override void Load(ContainerBuilder builder)
    {
        base.Load(builder);

        // An addon's CoopObjectRegistry<T> runs through an AddonRegistry<T>, the auto registry co-op knows how to use
        foreach (var type in GetConcreteTypes<object>())
        {
            var managedType = GetCoopObjectRegistryType(type);
            if (managedType == null) continue;

            var addonRegistryType = typeof(AddonRegistry<>).MakeGenericType(managedType);
            builder.RegisterType(type).As(typeof(CoopObjectRegistry<>).MakeGenericType(managedType)).SingleInstance().OnRelease(Release);
            builder.RegisterType(addonRegistryType).AsSelf().SingleInstance();
            activatedTypes.Add((addonRegistryType, type));
        }

        builder.RegisterBuildCallback(ActivateAddonTypes);
    }

    protected override void RegisterActivated(ContainerBuilder builder, Type type)
    {
        builder.RegisterType(type).AsSelf().SingleInstance().OnRelease(Release);
        activatedTypes.Add((type, type));
    }

    protected override void RegisterCommand(ContainerBuilder builder, Type type)
    {
        builder.RegisterType(type).AsSelf().InstancePerDependency().OnRelease(Release);
        builder.Register(context =>
        {
            var scope = context.Resolve<ILifetimeScope>();
            var loadedAddons = context.Resolve<ILoadedCoopAddons>();
            return new AddonCommand(type, () => (ICoopCommand)scope.Resolve(type), reason => loadedAddons.AddSkipped(assembly, reason));
        }).InstancePerDependency();
    }

    // A constructor that throws, such as an auto sync adding a property without a setter, skips only that type.
    private void ActivateAddonTypes(ILifetimeScope scope)
    {
        var autoSyncRegistry = scope.Resolve<AutoSyncRegistry>();
        var loadedAddons = scope.Resolve<ILoadedCoopAddons>();
        foreach (var (service, addonType) in activatedTypes)
        {
            try
            {
                autoSyncRegistry.AddAddonMembers(() => scope.Resolve(service));
            }
            catch (Exception e)
            {
                Logger.Error(e, "Coop addon {Assembly} could not create {Type}, so it was skipped", assembly.GetName().Name, addonType.FullName);
                loadedAddons.AddSkipped(assembly, $"creating {addonType.FullName} threw {e.GetBaseException().Message}");
            }
        }
    }

    // The container disposes addon types before co-op's own and stops at the first exception, which would leave co-op's
    // handlers subscribed into the next session.
    internal static void Release(object instance)
    {
        try
        {
            (instance as IDisposable)?.Dispose();
        }
        catch (Exception e)
        {
            Logger.Error(e, "Coop addon {Assembly} could not dispose {Type}", instance.GetType().Assembly.GetName().Name, instance.GetType().FullName);
        }
    }

    // The T of the CoopObjectRegistry<T> that type derives from, or null.
    private static Type GetCoopObjectRegistryType(Type type)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(CoopObjectRegistry<>))
                return current.GetGenericArguments()[0];
        }

        return null;
    }
}
