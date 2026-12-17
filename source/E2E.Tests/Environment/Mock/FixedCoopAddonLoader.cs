using Coop.Api;
using GameInterface.Services.Addons;
using System.Reflection;

namespace E2E.Tests.Environment.Mock;

/// <summary>Hands co-op a set addon, since tests have no active modules to scan.</summary>
internal class FixedCoopAddonLoader : ICoopAddonLoader
{
    private readonly CoopAddon[] addons;

    public FixedCoopAddonLoader(params CoopAddon[] addons)
    {
        this.addons = addons;
    }

    public AddonLoadResult LoadAddons() => new AddonLoadResult(addons, Array.Empty<SkippedAddon>());

    public string GetModuleId(Assembly assembly) => null;
}
