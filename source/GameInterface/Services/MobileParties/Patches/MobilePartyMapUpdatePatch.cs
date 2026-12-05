using Common;
using HarmonyLib;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobileParties.Patches;

/// <summary>Keeps the AI half of the map update on the server, and guards the party targets that vanilla reads as null there.</summary>
[HarmonyPatch(typeof(MobileParty), nameof(MobileParty.CheckAiForMapChangeAndUpdateIfNeeded))]
internal static class MobilePartyMapUpdatePatch
{
    [HarmonyPrefix]
    private static bool Prefix(MobileParty __instance)
    {
        // Clients drive no other party's AI, and while the save loads no player party is registered yet
        if (ModInformation.IsClient) return false;

        // A player-led army never gets an objective, and vanilla reads Army.AiBehaviorObject.Position for an army party moving to a point
        var armyHasNoObjective = __instance.Army != null && __instance.Army.AiBehaviorObject == null;
        if (__instance.DefaultBehavior == AiBehavior.GoToPoint && armyHasNoObjective) return false;

        return true;
    }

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
