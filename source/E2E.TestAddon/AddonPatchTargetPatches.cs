using HarmonyLib;

namespace E2E.TestAddon;

/// <summary>A patch with no patch category, like one in any mod, which co-op applies under the addon's own Harmony id.</summary>
[HarmonyPatch(typeof(AddonPatchTarget), nameof(AddonPatchTarget.Describe))]
internal class AddonPatchTargetPatches
{
    private static void Postfix(ref string __result)
    {
        __result = "patched";
    }
}
