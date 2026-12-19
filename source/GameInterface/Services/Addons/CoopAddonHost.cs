using Autofac;
using Common.Logging;
using Coop.Api;
using GameInterface.Services.Addons.Api;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameInterface.Services.Addons;

/// <summary>
/// The parts of coop addon support that last for the whole process: the loaded addons, how each addon's patches went, and
/// the Coop.Api statics that addon patches and loggers use. Co-op creates one and passes it to every session's
/// <see cref="AddonAssemblyModule"/>.
/// </summary>
public interface ICoopAddonHost
{
    /// <summary>
    /// Connects Coop.Api to co-op and loads the addons every session registers, with what was skipped, the first time
    /// it's called. Later calls return the same result.
    /// </summary>
    AddonLoadResult LoadAddons();

    /// <summary>
    /// Runs <paramref name="patch"/> the first time it's called for <paramref name="addon"/> and returns why that addon's
    /// patches failed, empty when they applied. Later sessions get the same answer without patching again.
    /// </summary>
    IReadOnlyList<string> PatchOnce(Assembly addon, Func<IReadOnlyList<string>> patch);
}

/// <inheritdoc cref="ICoopAddonHost"/>
public sealed class CoopAddonHost : ICoopAddonHost
{
    private readonly ICoopAddonLoader addonLoader;
    private readonly Dictionary<Assembly, IReadOnlyList<string>> patchFailures = new Dictionary<Assembly, IReadOnlyList<string>>();
    private AddonLoadResult addons;

    public CoopAddonHost()
        : this(new CoopAddonLoader())
    {
    }

    internal CoopAddonHost(ICoopAddonLoader addonLoader)
    {
        this.addonLoader = addonLoader;
    }

    /// <inheritdoc/>
    public AddonLoadResult LoadAddons() => addons ??= ConnectAndLoadAddons();

    // Connects Coop.Api before any addon loads, so the loggers addons keep in static fields get co-op's factory.
    private AddonLoadResult ConnectAndLoadAddons()
    {
        // Addon patches are static, so they resolve services through CoopServices from whichever session is active.
        CoopServices.SetResolver(type => ContainerProvider.TryGetContainer(out var scope) ? scope.ResolveOptional(type) : null);
        CoopLogManager.SetFactory(type =>
            new CoopLogger(LogManager.GetLogger(type), addonLoader.GetModuleId(type.Assembly) ?? type.Assembly.GetName().Name));
        return addonLoader.LoadAddons();
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> PatchOnce(Assembly addon, Func<IReadOnlyList<string>> patch)
    {
        if (!patchFailures.TryGetValue(addon, out var failures))
        {
            failures = patch();
            patchFailures.Add(addon, failures);
        }

        return failures;
    }
}
