using Coop.Api;
using HarmonyLib;

namespace E2E.TestAddon;

/// <summary>
/// The prefix the addon readme shows, with no patch category, like one in any mod, which co-op applies under the addon's
/// own Harmony id.
/// </summary>
[HarmonyPatch(typeof(AddonPatchTarget), nameof(AddonPatchTarget.Describe))]
internal class AddonPatchTargetPatches
{
    private static bool Prefix() => CoopServices.IsOriginalAllowed() || CoopServices.IsServer;
}
