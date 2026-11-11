using Common.Logging;
using Coop.Api;
using Serilog;
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.CampaignSystem;

namespace GameInterface.Services.Addons;

/// <summary>
/// Gives a <c>&lt;Singleton&gt;</c> of a <see cref="CoopAddonManifest"/> the same id on every machine, so AutoSync can
/// name it. Every machine makes its own instance, so creating one isn't sent.
/// </summary>
internal class ManifestSingletonRegistry<T> : CoopObjectRegistry<T> where T : class
{
    private static readonly ILogger Logger = LogManager.GetLogger<ManifestSingletonRegistry<T>>();

    private readonly MemberInfo instance;

    public ManifestSingletonRegistry(CoopAddonManifest.Singleton singleton)
    {
        instance = singleton.Instance;
    }

    public override IEnumerable<MethodBase> Constructors => Array.Empty<MethodBase>();

    public override void RegisterAllObjects()
    {
        var obj = instance switch
        {
            FieldInfo field => field.GetValue(null),
            PropertyInfo property => property.GetValue(null),
            _ => Campaign.Current?.GetCampaignBehavior<T>(),
        } as T;

        if (obj == null)
        {
            Logger.Warning("{Type} has no instance to register, so its synced members won't sync", typeof(T).FullName);
            return;
        }

        RegisterExistingObject(typeof(T).FullName, obj);
    }
}
