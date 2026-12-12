using GameInterface.AutoSync;
using HarmonyLib;

namespace E2E.TestAddon;

internal class AddonThingSync : IAutoSync
{
    public AddonThingSync(IAutoSyncRegistry registry)
    {
        registry.AddField(AccessTools.Field(typeof(AddonThing), nameof(AddonThing.Value)));
    }
}
