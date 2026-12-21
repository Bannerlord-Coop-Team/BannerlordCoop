using GameInterface.Services.MobileParties.Extensions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.GameComponents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MobilePartyAIs.Patches;

/// <summary>Lets a stronger nearby player party suppress an AI attack during initiative scoring.</summary>
[HarmonyPatch(typeof(DefaultMobilePartyAIModel), nameof(DefaultMobilePartyAIModel.GetBestInitiativeBehavior))]
internal static class StrongerPlayerAttackSuppressionPatch
{
    [HarmonyTranspiler]
    internal static IEnumerable<CodeInstruction> ReplaceStrongerMainPartyCheck(IEnumerable<CodeInstruction> instructions)
    {
        var codes = new List<CodeInstruction>(instructions);
        var isMainParty = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.IsMainParty));
        int matches = codes.Count(code => code.Calls(isMainParty));
        if (matches != 2)
            throw new InvalidOperationException($"Expected two IsMainParty reads in GetBestInitiativeBehavior, found {matches}.");

        var party = AccessTools.PropertyGetter(typeof(MobileParty), nameof(MobileParty.Party));
        var strength = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.EstimatedStrength));
        int index = codes.FindIndex(code => code.Calls(isMainParty));
        // Vanilla suppresses attacks when nearby.IsMainParty && nearby.Party.EstimatedStrength > attacker.Party.EstimatedStrength.
        if (index + 4 >= codes.Count || !codes[index + 3].Calls(party) || !codes[index + 4].Calls(strength))
            throw new InvalidOperationException("Expected the first IsMainParty read to guard the stronger-party comparison.");

        // The server has no main party on the map. Keep the second read for vanilla's ally-strength sum.
        codes[index] = new CodeInstruction(codes[index])
        {
            opcode = OpCodes.Call,
            operand = AccessTools.Method(typeof(StrongerPlayerAttackSuppressionPatch), nameof(IsActivePlayerParty))
        };
        return codes;
    }

    // Parked offline player parties are inactive and cannot suppress an attack.
    private static bool IsActivePlayerParty(MobileParty party) => party.IsActive && party.IsPlayerParty();
}
