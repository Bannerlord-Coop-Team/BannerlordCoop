using Coop.Api;
using GameInterface.Registry.Auto;
using GameInterface.Services.ObjectManager;
using Serilog;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Runs an addon's <see cref="CoopObjectRegistry{T}"/> as one of co-op's auto registries, which addons can't subclass
/// because they only reference Coop.Api.
/// </summary>
public class AddonObjectRegistry<T> : AutoRegistryBase<T> where T : class
{
    private readonly CoopObjectRegistry<T> addonRegistry;
    private readonly ILoadedCoopAddons loadedAddons;

    public AddonObjectRegistry(
        CoopObjectRegistry<T> addonRegistry,
        ILogger logger,
        IAutoRegistryFactory autoRegistryFactory,
        IObjectManager objectManager,
        ILoadedCoopAddons loadedAddons)
        : base(logger, objectManager)
    {
        this.addonRegistry = addonRegistry;
        this.loadedAddons = loadedAddons;

        // Checked before the factory, which would otherwise fail on one with the type already half registered.
        ThrowIfAnyIsNull(addonRegistry.Constructors, nameof(Constructors));
        ThrowIfAnyIsNull(addonRegistry.DestroyMethods, nameof(DestroyMethods));
        ThrowIfAnyCantDestroy(addonRegistry.DestroyMethods);

        autoRegistryFactory.AddRegistry(this);
    }

    public override IEnumerable<MethodBase> Constructors => addonRegistry.Constructors;

    public override IEnumerable<MethodBase> DestroyMethods => addonRegistry.DestroyMethods;

    // Server start, client loading and every join's id map run all registries in one loop, so a throw here would stop them.
    public override void RegisterAllObjects()
    {
        try
        {
            addonRegistry.RegisterAllObjects(RegisterExistingObject);
        }
        catch (Exception e)
        {
            loadedAddons.AddFailure(addonRegistry.GetType().Assembly, $"{addonRegistry.GetType().FullName}.{nameof(RegisterAllObjects)}", e);
        }
    }

    public override void OnClientCreated(T obj, string id) => addonRegistry.OnClientCreated(obj, id);

    public override void OnClientDestroyed(T obj, string id) => addonRegistry.OnClientDestroyed(obj, id);

    public override void OnServerCreated(T obj, string id) => addonRegistry.OnServerCreated(obj, id);

    public override void OnServerDestroyed(T obj, string id) => addonRegistry.OnServerDestroyed(obj, id);

    private void ThrowIfAnyIsNull(IEnumerable<MethodBase> methods, string property)
    {
        if (methods.Contains(null))
            throw new ArgumentException($"{addonRegistry.GetType().FullName}.{property} has a null method, which looking up a misspelled name gives");
    }

    // The destroy patch sends the instance the method runs on, and Harmony only logs a method it can't patch.
    private void ThrowIfAnyCantDestroy(IEnumerable<MethodBase> methods)
    {
        foreach (var method in methods)
        {
            if (method.IsStatic) Throw("it's static");
            if (method.IsAbstract) Throw("it's abstract");
            if (method.ContainsGenericParameters) Throw("it's generic");
            if (!typeof(T).IsAssignableFrom(method.DeclaringType)) Throw($"it isn't a method of {typeof(T).Name}");

            void Throw(string reason) => throw new ArgumentException(
                $"{addonRegistry.GetType().FullName}.{nameof(DestroyMethods)} can't have {method.DeclaringType}.{method.Name}, because {reason}");
        }
    }
}
