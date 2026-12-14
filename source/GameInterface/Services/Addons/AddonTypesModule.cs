using Autofac;
using Coop.Api.Commands;
using Common.Logging;
using Coop.Api.Messaging;
using Common.Util;
using Coop.Api;
using GameInterface.AutoSync;
using Coop.Api.AutoSync;
using GameInterface.Registry.Auto;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers one optional assembly's handlers, game abstractions, auto registries, auto syncs and coop commands, and
/// applies its patches. Used for each coop addon and for Coop.Naval.
/// </summary>
public class AddonTypesModule : Autofac.Module
{
    // An addon's commands are keyed with this, so the command registry skips a bad one instead of stopping co-op.
    internal const string AddonCommandKey = "CoopAddonCommand";

    private static readonly ILogger Logger = LogManager.GetLogger<AddonTypesModule>();

    private readonly Assembly assembly;
    private readonly string patchCategory;
    private readonly bool skipFailures;

    /// <param name="patchCategory">Co-op's category for the assembly's patches.</param>
    public AddonTypesModule(Assembly assembly, string patchCategory)
        : this(assembly, patchCategory, skipFailures: false)
    {
    }

    private AddonTypesModule(Assembly assembly, string patchCategory, bool skipFailures)
    {
        this.assembly = assembly;
        this.patchCategory = patchCategory;
        this.skipFailures = skipFailures;
    }

    /// <summary>
    /// A mod's coop addon: a type or patch that fails is logged and skipped instead of stopping co-op, and its
    /// uncategorized patches apply under its own Harmony id.
    /// </summary>
    public static AddonTypesModule ForAddon(Assembly assembly) => new AddonTypesModule(assembly, null, skipFailures: true);

    protected override void Load(ContainerBuilder builder)
    {
        // Checked before anything is registered, so a skipped addon leaves nothing half registered
        var gameAbstractions = new Dictionary<Type, Type>();
        foreach (var type in GetConcreteTypes<IGameAbstraction>())
        {
            var interfaceToRegister = type.GetInterfaces().SingleOrDefault(
                i => typeof(IGameAbstraction).IsAssignableFrom(i) &&
                i != typeof(IGameAbstraction));

            if (interfaceToRegister == null)
            {
                var message = $"{type} must inherit from an interface that inherits from {nameof(IGameAbstraction)}";
                if (!skipFailures) throw new InvalidOperationException(message);

                Logger.Error("Skipping coop addon {Assembly}: {Reason}", assembly.GetName().Name, message);
                return;
            }

            gameAbstractions.Add(type, interfaceToRegister);
        }

        builder.RegisterInstance(skipFailures
            ? HarmonyPatchCategoryRegistration.ForAddon(assembly)
            : new HarmonyPatchCategoryRegistration(assembly, patchCategory));

        // Handlers subscribe, registries join the factory and auto syncs add their members when they're created, so
        // these are created as the container is built, before AutoSyncPatcher builds
        var addonActivatedTypes = new List<Type>();
        void RegisterActivated(Type type, Type service)
        {
            var registration = builder.RegisterType(type).As(service).SingleInstance();
            if (skipFailures) addonActivatedTypes.Add(service);
            else registration.AutoActivate();
        }

        foreach (var type in GetConcreteTypes<IHandler>())
        {
            RegisterActivated(type, type);
        }

        foreach (var gameAbstraction in gameAbstractions)
        {
            builder.RegisterType(gameAbstraction.Key).As(gameAbstraction.Value).SingleInstance();
        }

        // RegistryModule only scans GameInterface, so the assembly's registries are registered here
        foreach (var type in GetConcreteTypes<object>().Where(IsAutoRegistry))
        {
            RegisterActivated(type, type);
        }

        // An addon's CoopObjectRegistry<T> runs through an AddonRegistry<T>, the auto registry co-op knows how to use
        foreach (var type in GetConcreteTypes<object>())
        {
            var managedType = GetCoopObjectRegistryType(type);
            if (managedType == null) continue;

            var addonRegistryType = typeof(AddonRegistry<>).MakeGenericType(managedType);
            builder.RegisterType(type).As(typeof(CoopObjectRegistry<>).MakeGenericType(managedType)).SingleInstance();
            RegisterActivated(addonRegistryType, addonRegistryType);
        }

        // AutoSyncModule only scans GameInterface
        foreach (var type in GetConcreteTypes<IAutoSync>())
        {
            RegisterActivated(type, type);
        }

        foreach (var type in GetConcreteTypes<ICoopCommand>())
        {
            var registration = builder.RegisterType(type).InstancePerDependency();
            if (skipFailures) registration.Keyed<ICoopCommand>(AddonCommandKey);
            else registration.As<ICoopCommand>();
        }

        if (skipFailures)
            builder.RegisterBuildCallback(scope => ActivateAddonTypes(scope, addonActivatedTypes));
    }

    // A constructor that throws, such as an auto sync adding a property without a setter, skips only that type.
    private void ActivateAddonTypes(ILifetimeScope scope, IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            try
            {
                scope.Resolve(type);
            }
            catch (Exception e)
            {
                Logger.Error(e, "Coop addon {Assembly} could not create {Type}, so it was skipped", assembly.GetName().Name, type.FullName);
            }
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

    private static bool IsAutoRegistry(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAutoRegistry<>));

    private IEnumerable<Type> GetConcreteTypes<T>() =>
        assembly.GetTypes().Where(t => typeof(T).IsAssignableFrom(t) && t.IsConcrete());
}
