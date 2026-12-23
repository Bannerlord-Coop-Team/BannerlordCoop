using Coop.Api.AutoSync;

namespace E2E.TestAddon;

internal class AddonThingSync : IAutoSync
{
    public AddonThingSync(IAutoSyncRegistry registry)
    {
        registry.AddField((AddonThing thing) => thing.Value);
        registry.AddField((AddonThing thing) => thing.ChangedAt);
    }
}
