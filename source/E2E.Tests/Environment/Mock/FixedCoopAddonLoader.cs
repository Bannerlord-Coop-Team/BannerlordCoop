using Coop.Api;
using GameInterface.Services.Addons;

namespace E2E.Tests.Environment.Mock;

/// <summary>Hands co-op a set addon, since tests have no active modules to scan.</summary>
internal class FixedCoopAddonLoader : ICoopAddonLoader
{
    private readonly CoopAddon[] addons;

    public FixedCoopAddonLoader(params CoopAddon[] addons)
    {
        this.addons = addons;
    }

    public IReadOnlyList<CoopAddon> LoadAddons(ICollection<(string File, string Reason)> skipped) => addons;
}
