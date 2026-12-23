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
    private readonly ILoadedCoopAddons loadedAddons;

    // Each type to create once the container is built, and the addon's class to name if that fails.
    private readonly List<(Type Service, Type AddonType)> activatedTypes = new List<(Type, Type)>();

    public AddonTypesModule(Assembly assembly, ILoadedCoopAddons loadedAddons)
        : base(assembly)
    {
        this.assembly = assembly;
        this.loadedAddons = loadedAddons;
    }

    protected override void Load(ContainerBuilder builder)
    {
        // An addon's CoopObjectRegistry<T> runs through an AddonObjectRegistry<T>, the auto registry co-op knows how to use.
        // They're created first, so an auto sync's dictionary check sees the types they manage.
        foreach (var type in GetConcreteTypes<object>())
        {
            var managedType = GetCoopObjectRegistryType(type);
            if (managedType == null || SkipIfCantCreate(type)) continue;

            var addonRegistryType = typeof(AddonObjectRegistry<>).MakeGenericType(managedType);
            builder.RegisterType(type).As(typeof(CoopObjectRegistry<>).MakeGenericType(managedType)).SingleInstance().OnRelease(Release);
            builder.RegisterType(addonRegistryType).AsSelf().SingleInstance();
            activatedTypes.Add((addonRegistryType, type));
        }

        base.Load(builder);
        builder.RegisterBuildCallback(ActivateAddonTypes);
    }

    protected override void RegisterActivated(ContainerBuilder builder, Type type)
    {
        if (SkipIfCantCreate(type)) return;

        builder.RegisterType(type).AsSelf().SingleInstance().OnRelease(Release);
        activatedTypes.Add((type, type));
    }

    protected override void RegisterCommand(ContainerBuilder builder, Type type)
    {
        if (SkipIfCantCreate(type)) return;

        builder.RegisterType(type).AsSelf().InstancePerDependency().OnRelease(Release);
        builder.Register(context =>
        {
            var scope = context.Resolve<ILifetimeScope>();
            Func<ICoopCommand> create = () => (ICoopCommand)scope.Resolve(type);
            Action<Exception> reportFailure = e => loadedAddons.AddFailure(assembly, $"adding command {type.FullName}", e);
            return new AddonCommand(create, reportFailure);
        }).InstancePerDependency();
    }

    // A constructor that throws, such as an auto sync adding a property without a setter, skips only that type.
    private void ActivateAddonTypes(ILifetimeScope scope)
    {
        var autoSyncRegistry = scope.Resolve<AutoSyncRegistry>();
        foreach (var (service, addonType) in activatedTypes)
        {
            try
            {
                autoSyncRegistry.AddAddonMembers(() => scope.Resolve(service));
            }
            catch (Exception e)
            {
                loadedAddons.AddFailure(assembly, $"creating {addonType.FullName}", e);
            }
        }
    }

    /// <summary>
    /// False for a type Autofac can't create. Autofac only uses public constructors, and throws for a type without one when
    /// the container is built, which would stop the session.
    /// </summary>
    internal static bool CanCreate(Type type) => !type.IsAbstract && type.GetConstructors().Length > 0;

    internal static string CantCreateReason(Type type) => $"{type.FullName} needs to be a non-abstract class with a public constructor";

    // True, with the type logged and listed as skipped, when Autofac can't create it.
    private bool SkipIfCantCreate(Type type)
    {
        if (CanCreate(type)) return false;

        Logger.Error("Coop addon {Assembly} failed, {Reason}", assembly.GetName().Name, CantCreateReason(type));
        loadedAddons.AddSkipped(assembly, CantCreateReason(type));
        return true;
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
