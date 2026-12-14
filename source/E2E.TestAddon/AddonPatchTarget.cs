using System.Runtime.CompilerServices;

namespace E2E.TestAddon;

/// <summary>Stands in for a game method a mod patches, patched by <see cref="AddonPatchTargetPatches"/>.</summary>
public static class AddonPatchTarget
{
    // A caller that inlines this would skip the patch.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Describe() => "unpatched";
}
