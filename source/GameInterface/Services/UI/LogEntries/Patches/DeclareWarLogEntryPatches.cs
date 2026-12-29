using HarmonyLib;
using TaleWorlds.CampaignSystem.LogEntries;

namespace GameInterface.Services.UI.LogEntries.Patches;

/// <summary>Keeps an incomplete war declaration from interrupting the search for a lord's next line.</summary>
[HarmonyPatch(typeof(DeclareWarLogEntry), nameof(DeclareWarLogEntry.GetConversationScoreAndComment))]
internal class DeclareWarLogEntryPatches
{
    [HarmonyPrefix]
    private static bool Prefix(DeclareWarLogEntry __instance, ref string comment, ref ImportanceEnum score)
    {
        // Closing a clan clears the retiring hero's clan before the client receives the leader change.
        if (__instance.Faction1?.Leader?.Clan != null) return true;

        comment = string.Empty;
        score = ImportanceEnum.Zero;
        return false;
    }
}
