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
/// server gets the player troops received damage multiplier.
/// </summary>
[HarmonyPatch(typeof(MapEvent), nameof(MapEvent.SimulateSingleTroopHit))]
internal class SimulatedTroopHitDifficultyPatch
{
    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        int checkIndex = FindDifficultyCheck(codes, out int struckLocal);
        var skipLabel = codes[checkIndex + 1].operand;

        var loadStruckParty = CodeInstruction.LoadLocal(struckLocal);
        loadStruckParty.labels.AddRange(codes[checkIndex - 1].labels);

        codes.RemoveRange(checkIndex - 1, 6);
        codes.InsertRange(checkIndex - 1, new[]
        {
            loadStruckParty,
            CodeInstruction.Call(() => PartyBaseExtensions.IsPlayerParty(default)),
            new CodeInstruction(OpCodes.Brfalse, skipLabel),
        });
        return codes;
    }

    // Expected IL: if (IsPlayerSimulation && struckParty == PartyBase.MainParty) as
    // ldarg.0, call IsPlayerSimulation, brfalse skip, ldloc struckParty, call MainParty, bne.un skip.
    private static int FindDifficultyCheck(List<CodeInstruction> codes, out int struckLocal)
    {
        var isPlayerSimulation = AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation));
        var mainParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));
        var getAllocatedTroopParty = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));

        int checkIndex = codes.FindIndex(instruction => instruction.Calls(isPlayerSimulation));
        if (checkIndex <= 0 || checkIndex + 4 >= codes.Count)
            throw new InvalidOperationException("Failed to find the player damage difficulty check in MapEvent.SimulateSingleTroopHit.");

        if (!codes[checkIndex - 1].IsLdarg(0)
            || !IsBrfalse(codes[checkIndex + 1].opcode)
            || !codes[checkIndex + 2].IsLdloc()
            || !codes[checkIndex + 3].Calls(mainParty)
            || !IsBneUn(codes[checkIndex + 4].opcode))
            throw new InvalidOperationException("The player damage difficulty check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        // Harmony gives each branch its own label, so both skips must land on the same instruction.
        var simulationSkip = (Label)codes[checkIndex + 1].operand;
        var mainPartySkip = (Label)codes[checkIndex + 4].operand;
        if (!codes.Any(code => code.labels.Contains(simulationSkip) && code.labels.Contains(mainPartySkip)))
            throw new InvalidOperationException("The player damage difficulty check no longer skips to one place in MapEvent.SimulateSingleTroopHit.");

        struckLocal = codes[checkIndex + 2].LocalIndex();
        // Confirm the loaded local holds the struck side's GetAllocatedTroopParty result and not the striker's.
        int lastAllocatedPartyCall = codes.FindLastIndex(checkIndex, instruction => instruction.Calls(getAllocatedTroopParty));
        if (lastAllocatedPartyCall < 0 || lastAllocatedPartyCall + 1 >= checkIndex)
            throw new InvalidOperationException("Failed to find the struck party in MapEvent.SimulateSingleTroopHit.");

        var struckPartyStore = codes[lastAllocatedPartyCall + 1];
        if (!struckPartyStore.IsStloc() || struckPartyStore.LocalIndex() != struckLocal)
            throw new InvalidOperationException("Failed to confirm the struck party local in MapEvent.SimulateSingleTroopHit.");

        return checkIndex;
    }

    private static bool IsBrfalse(OpCode opcode) => opcode == OpCodes.Brfalse || opcode == OpCodes.Brfalse_S;

    private static bool IsBneUn(OpCode opcode) => opcode == OpCodes.Bne_Un || opcode == OpCodes.Bne_Un_S;
}
