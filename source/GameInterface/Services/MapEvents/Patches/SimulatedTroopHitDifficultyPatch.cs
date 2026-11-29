using Common;
using GameInterface.Services.PartyBases.Extensions;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
        int difficultyCheckIndex = FindDifficultyCheck(codes);
        var isReceivedDamageScaled = AccessTools.Method(typeof(SimulatedTroopHitDifficultyPatch), nameof(IsReceivedDamageScaled));

        // Keep ldarg.0 and ldloc struckParty as IsReceivedDamageScaled's arguments, and reuse bne.un's skip label.
        codes[difficultyCheckIndex + 3].opcode = OpCodes.Call;
        codes[difficultyCheckIndex + 3].operand = isReceivedDamageScaled;
        codes[difficultyCheckIndex + 4].opcode = OpCodes.Brfalse;
        codes.RemoveRange(difficultyCheckIndex, 2);
        return codes;
    }

    private static int FindDifficultyCheck(List<CodeInstruction> codes)
    {
        var isPlayerSimulation = AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation));
        var mainParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));

        int i = codes.FindIndex(instruction => instruction.Calls(isPlayerSimulation));
        if (i <= 0 || i + 4 >= codes.Count)
            throw new InvalidOperationException("Failed to find the player damage difficulty check in MapEvent.SimulateSingleTroopHit.");

        int struckPartyLocal = FindStruckPartyLocal(codes);
        bool isSimulationSkipBranch = codes[i + 1].opcode == OpCodes.Brfalse || codes[i + 1].opcode == OpCodes.Brfalse_S;
        bool isMainPartySkipBranch = codes[i + 4].opcode == OpCodes.Bne_Un || codes[i + 4].opcode == OpCodes.Bne_Un_S;

        if (!codes[i - 1].IsLdarg(0)
            || !isSimulationSkipBranch
            || !codes[i + 3].Calls(mainParty)
            || !isMainPartySkipBranch)
            throw new InvalidOperationException("The player damage difficulty check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        if (!LoadsStruckParty(codes[i + 2], struckPartyLocal))
            throw new InvalidOperationException("The player damage difficulty check no longer tests the struck party in MapEvent.SimulateSingleTroopHit.");

        bool sameSkipTarget = codes[i + 1].operand is Label simulationSkip
            && codes[i + 4].operand is Label mainPartySkip
            && codes.Any(code => code.labels.Contains(simulationSkip) && code.labels.Contains(mainPartySkip));
        if (!sameSkipTarget)
            throw new InvalidOperationException("The player damage difficulty check branches no longer share a skip target in MapEvent.SimulateSingleTroopHit.");

        return i;
    }

    // Vanilla resolves striker party then struck party via MapEventSide.GetAllocatedTroopParty.
    private static int FindStruckPartyLocal(List<CodeInstruction> codes)
    {
        var getAllocatedTroopParty = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));
        int strikerCall = codes.FindIndex(instruction => instruction.Calls(getAllocatedTroopParty));
        int struckCall = strikerCall >= 0
            ? codes.FindIndex(strikerCall + 1, instruction => instruction.Calls(getAllocatedTroopParty))
            : -1;

        if (struckCall < 0
            || struckCall + 1 >= codes.Count
            || !codes[struckCall + 1].IsStloc()
            || !TryGetLocalIndex(codes[struckCall + 1], out int struckPartyLocal))
            throw new InvalidOperationException("Failed to find the struck party local in MapEvent.SimulateSingleTroopHit.");

        return struckPartyLocal;
    }

    private static bool LoadsStruckParty(CodeInstruction instruction, int struckPartyLocal) =>
        instruction.IsLdloc()
        && instruction.opcode != OpCodes.Ldloca
        && instruction.opcode != OpCodes.Ldloca_S
        && TryGetLocalIndex(instruction, out int localIndex)
        && localIndex == struckPartyLocal;

    private static bool TryGetLocalIndex(CodeInstruction instruction, out int localIndex)
    {
        if (instruction.operand is LocalVariableInfo local)
        {
            localIndex = local.LocalIndex;
            return true;
        }

        localIndex = instruction.opcode.Value switch
        {
            var value when value == OpCodes.Ldloc_0.Value || value == OpCodes.Stloc_0.Value => 0,
            var value when value == OpCodes.Ldloc_1.Value || value == OpCodes.Stloc_1.Value => 1,
            var value when value == OpCodes.Ldloc_2.Value || value == OpCodes.Stloc_2.Value => 2,
            var value when value == OpCodes.Ldloc_3.Value || value == OpCodes.Stloc_3.Value => 3,
            _ => -1,
        };
        return localIndex >= 0;
    }

    private static bool IsReceivedDamageScaled(MapEvent mapEvent, PartyBase struckParty)
    {
        // The server has no MainParty and scales every player party instead.
        if (ModInformation.IsServer) return struckParty.IsPlayerParty();

        // Outside a co-op session the client runs vanilla rounds, so keep vanilla's MainParty rule.
        return mapEvent.IsPlayerSimulation && struckParty == PartyBase.MainParty;
    }
}
