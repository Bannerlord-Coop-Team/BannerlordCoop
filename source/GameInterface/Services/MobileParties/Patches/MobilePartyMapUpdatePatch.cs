using Common;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Patches;

/// <summary>Keeps the AI half of the map update on the server, and restores the movement destination for a pursuing party there.</summary>
[HarmonyPatch(typeof(MobileParty), nameof(MobileParty.CheckAiForMapChangeAndUpdateIfNeeded))]
internal static class MobilePartyMapUpdatePatch
{
    // Clients drive no other party's AI, and while the save loads no player party is registered yet, so they all look like AI parties
    [HarmonyPrefix]
    private static bool Prefix() => ModInformation.IsServer;

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var behaviorParty = AccessTools.PropertyGetter(typeof(MobilePartyAi), nameof(MobilePartyAi.AiBehaviorPartyBase));
        var resolveTarget = AccessTools.Method(typeof(MobilePartyMapUpdatePatch), nameof(ResolveGoAroundPartyTarget));
        // the GoAroundParty case is the only AiBehaviorPartyBase read in this method
        return instructions.MethodReplacer(behaviorParty, resolveTarget);
    }

    private static PartyBase ResolveGoAroundPartyTarget(MobilePartyAi ai)
    {
        // SetMoveGoAroundParty saves TargetParty even when short-term AI has no target.
        return ai.AiBehaviorPartyBase ?? ai._mobileParty.TargetParty?.Party;
    }
}
