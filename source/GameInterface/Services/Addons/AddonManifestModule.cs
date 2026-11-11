using Autofac;
using Common.Logging;
using Coop.Api;
using GameInterface.AutoSync;
using Serilog;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// Registers what a <see cref="CoopAddonManifest"/> names, the same way <see cref="AddonTypesModule"/> registers a coop
/// addon's classes. A member or registry that fails is logged and skipped on its own.
/// </summary>
internal class AddonManifestModule : Autofac.Module
{
    private static readonly ILogger Logger = LogManager.GetLogger<AddonManifestModule>();

    private readonly CoopAddonManifest manifest;

    public AddonManifestModule(CoopAddonManifest manifest)
    {
        this.manifest = manifest;
    }

    protected override void Load(ContainerBuilder builder)
    {
        if (manifest.ServerOnlyMethods.Count > 0)
            builder.RegisterInstance(new ManifestPatchRegistration(manifest.Name, manifest.ServerOnlyMethods)).As<IHarmonyPatchRegistration>();

        var registryTypes = new List<Type>();
        foreach (var singleton in manifest.Singletons)
        {
            builder.RegisterType(typeof(ManifestSingletonRegistry<>).MakeGenericType(singleton.Type))
                .As(typeof(CoopObjectRegistry<>).MakeGenericType(singleton.Type))
                .WithParameter(new TypedParameter(typeof(CoopAddonManifest.Singleton), singleton))
                .SingleInstance();

            var addonRegistryType = typeof(AddonRegistry<>).MakeGenericType(singleton.Type);
            builder.RegisterType(addonRegistryType).SingleInstance();
            registryTypes.Add(addonRegistryType);
        }

        // Created as the container is built, before AutoSyncPatcher builds, like an addon's registries and auto syncs
        builder.RegisterBuildCallback(scope => Activate(scope, registryTypes));
    }

    private void Activate(ILifetimeScope scope, IEnumerable<Type> registryTypes)
    {
        foreach (var registryType in registryTypes)
        {
            try
            {
                scope.Resolve(registryType);
            }
            catch (Exception e)
            {
                Logger.Error(e, "{Module}'s {File} could not create {Type}, so it was skipped", manifest.Name, CoopAddonManifest.FileName, registryType);
            }
        }

        var registry = scope.Resolve<IAutoSyncRegistry>();
        foreach (var sync in manifest.SyncMembers)
        {
            try
            {
                if (sync.Member is FieldInfo field) registry.AddField(field, coalesce: sync.Coalesce);
                else registry.AddProperty((PropertyInfo)sync.Member, coalesce: sync.Coalesce);
            }
            catch (Exception e)
            {
                Logger.Error(e, "{Module}'s {File} could not sync {Type}.{Member}, so it was skipped",
                    manifest.Name, CoopAddonManifest.FileName, sync.Member.DeclaringType, sync.Member.Name);
            }
        }
    }
}
