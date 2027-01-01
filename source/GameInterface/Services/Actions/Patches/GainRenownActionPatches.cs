using Common;
using GameInterface.Policies;
using HarmonyLib;
using TaleWorlds.CampaignSystem.Actions;

namespace GameInterface.Services.Actions.Patches;

/// <summary>Leaves renown awards to the server, which replicates the new total.</summary>
[HarmonyPatch(typeof(GainRenownAction))]
internal class GainRenownActionPatches
{
    // Character creation can award starting renown, but a quest replay under AllowedThread must not pay again.
    [HarmonyPatch(nameof(GainRenownAction.ApplyInternal))]
    static bool Prefix() => ModInformation.IsServer || CallOriginalPolicy.IsOriginalAllowedForOwnershipGate();
}
