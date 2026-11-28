using Common;
using GameInterface.Services.PartyBases.Extensions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using TaleWorlds.CampaignSystem.MapEvents;
using TaleWorlds.CampaignSystem.Party;

namespace GameInterface.Services.MapEvents.Patches;

/// <summary>
/// Replaces vanilla's <c>PartyBase.MainParty</c> damage difficulty check in auto resolve so every player party on the
/// server gets the player troops received damage multiplier. Uses a transpiler because the check sits mid-method.
/// </summary>
[HarmonyPatch(typeof(MapEvent), nameof(MapEvent.SimulateSingleTroopHit))]
internal class SimulatedTroopHitDifficultyPatch
{
    // Expected IL: if (IsPlayerSimulation && struckParty == PartyBase.MainParty) as
    // ldarg.0, call IsPlayerSimulation, brfalse skip, ldloc struckParty, call MainParty, bne.un skip.
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var isPlayerSimulation = AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation));
        var mainParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));
        var getAllocatedTroopParty = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));
        var scalesReceivedDamage = AccessTools.Method(typeof(SimulatedTroopHitDifficultyPatch), nameof(ScalesReceivedDamage));

        int i = codes.FindIndex(instruction => instruction.Calls(isPlayerSimulation));
        if (i <= 0 || i + 4 >= codes.Count)
            throw new InvalidOperationException("Failed to find the player damage difficulty check in MapEvent.SimulateSingleTroopHit.");

        bool isSimulationSkipBranch = codes[i + 1].opcode == OpCodes.Brfalse || codes[i + 1].opcode == OpCodes.Brfalse_S;
        bool isMainPartySkipBranch = codes[i + 4].opcode == OpCodes.Bne_Un || codes[i + 4].opcode == OpCodes.Bne_Un_S;
        bool sameSkipTarget = codes[i + 1].operand is Label simulationSkip
            && codes[i + 4].operand is Label mainPartySkip
            && FindLabelTarget(codes, simulationSkip) is int skipTarget
            && skipTarget >= 0
            && skipTarget == FindLabelTarget(codes, mainPartySkip);

        int firstPartyCall = codes.FindIndex(0, i, code => code.Calls(getAllocatedTroopParty));
        int struckPartyCall = codes.FindLastIndex(i - 1, code => code.Calls(getAllocatedTroopParty));
        bool loadsStruckParty = firstPartyCall >= 0
            && struckPartyCall > firstPartyCall
            && struckPartyCall + 1 < i
            && codes[struckPartyCall + 1].IsStloc()
            && codes[i + 2].IsLdloc()
            && codes[i + 2].LocalIndex() == codes[struckPartyCall + 1].LocalIndex();

        if (!codes[i - 1].IsLdarg(0)
            || !isSimulationSkipBranch
            || !loadsStruckParty
            || !codes[i + 3].Calls(mainParty)
            || !isMainPartySkipBranch
            || !sameSkipTarget)
            throw new InvalidOperationException("The player damage difficulty check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        // Keep ldarg.0 and ldloc struck as ScalesReceivedDamage's arguments, and reuse bne.un's skip label.
        codes[i + 3].opcode = OpCodes.Call;
        codes[i + 3].operand = scalesReceivedDamage;
        codes[i + 4].opcode = OpCodes.Brfalse;
        codes.RemoveRange(i, 2);
        return codes;
    }

    private static int FindLabelTarget(List<CodeInstruction> codes, Label label) =>
        codes.FindIndex(code => code.labels.Contains(label));

    private static bool ScalesReceivedDamage(MapEvent mapEvent, PartyBase struckParty)
    {
        // The client branch keeps vanilla's MainParty rule whenever CallOriginalPolicy admits a round;
        // the server has no MainParty and scales every player party instead.
        if (ModInformation.IsServer) return struckParty.IsPlayerParty();

        return mapEvent.IsPlayerSimulation && struckParty == PartyBase.MainParty;
    }
}
