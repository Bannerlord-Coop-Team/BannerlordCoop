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
    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var codes = instructions.ToList();
        var (simulationCall, simulationSkipBranch, mainPartyCall, mainPartySkipBranch) = FindDifficultyCheck(codes);
        var isReceivedDamageScaled = AccessTools.Method(typeof(SimulatedTroopHitDifficultyPatch), nameof(IsReceivedDamageScaled));

        // Keep ldarg.0 and ldloc struckParty as IsReceivedDamageScaled's arguments, and reuse bne.un's skip label.
        mainPartyCall.opcode = OpCodes.Call;
        mainPartyCall.operand = isReceivedDamageScaled;
        mainPartySkipBranch.opcode = OpCodes.Brfalse;
        codes.Remove(simulationCall);
        codes.Remove(simulationSkipBranch);
        return codes;
    }

    private static (
        CodeInstruction SimulationCall,
        CodeInstruction SimulationSkipBranch,
        CodeInstruction MainPartyCall,
        CodeInstruction MainPartySkipBranch) FindDifficultyCheck(List<CodeInstruction> codes)
    {
        var isPlayerSimulation = AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation));
        var mainParty = AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));

        int struckPartyLocal = FindStruckPartyLocal(codes);
        var matches = Enumerable.Range(0, Math.Max(0, codes.Count - 5))
            .Where(start => MatchesDifficultyCheck(codes, start, struckPartyLocal, isPlayerSimulation, mainParty))
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one player damage difficulty check in MapEvent.SimulateSingleTroopHit, found {matches.Length}.");

        int match = matches[0];
        var simulationCall = codes[match + 1];
        var simulationSkipBranch = codes[match + 2];
        if (simulationCall.labels.Count != 0 || simulationSkipBranch.labels.Count != 0)
            throw new InvalidOperationException("Removed difficulty-check instructions carry branch labels in MapEvent.SimulateSingleTroopHit.");
        if (simulationCall.blocks.Count != 0 || simulationSkipBranch.blocks.Count != 0)
            throw new InvalidOperationException("Removed difficulty-check instructions carry exception block boundaries in MapEvent.SimulateSingleTroopHit.");

        return (simulationCall, simulationSkipBranch, codes[match + 4], codes[match + 5]);
    }

    private static bool MatchesDifficultyCheck(List<CodeInstruction> codes, int start, int struckPartyLocal,
        MethodInfo isPlayerSimulation, MethodInfo mainParty)
    {
        if (!codes[start].IsLdarg(0) || !codes[start + 1].Calls(isPlayerSimulation))
            return false;

        var simulationSkip = codes[start + 2];
        var struckPartyLoad = codes[start + 3];
        var mainPartySkip = codes[start + 5];
        bool skipsWhenNotSimulating = simulationSkip.opcode == OpCodes.Brfalse || simulationSkip.opcode == OpCodes.Brfalse_S;
        bool skipsWhenNotMainParty = mainPartySkip.opcode == OpCodes.Bne_Un || mainPartySkip.opcode == OpCodes.Bne_Un_S;
        if (!skipsWhenNotSimulating || !skipsWhenNotMainParty || !codes[start + 4].Calls(mainParty))
            return false;
        if (!struckPartyLoad.IsLdloc() || struckPartyLoad.LocalIndex() != struckPartyLocal)
            return false;
        if (simulationSkip.operand is not Label simulationSkipLabel || mainPartySkip.operand is not Label mainPartySkipLabel)
            return false;

        return codes.Any(code => code.labels.Contains(simulationSkipLabel) && code.labels.Contains(mainPartySkipLabel));
    }

    // Vanilla resolves striker party then struck party via MapEventSide.GetAllocatedTroopParty.
    private static int FindStruckPartyLocal(List<CodeInstruction> codes)
    {
        var getAllocatedTroopParty = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));
        int strikerCall = codes.FindIndex(instruction => instruction.Calls(getAllocatedTroopParty));
        if (strikerCall < 0)
            throw new InvalidOperationException("The striker's GetAllocatedTroopParty call was not found in MapEvent.SimulateSingleTroopHit.");

        int struckCall = codes.FindIndex(strikerCall + 1, instruction => instruction.Calls(getAllocatedTroopParty));
        if (struckCall < 0)
            throw new InvalidOperationException("The struck party's GetAllocatedTroopParty call was not found in MapEvent.SimulateSingleTroopHit.");

        if (struckCall + 1 >= codes.Count || !codes[struckCall + 1].IsStloc())
            throw new InvalidOperationException("The struck party's GetAllocatedTroopParty result is no longer stored in a local in MapEvent.SimulateSingleTroopHit.");

        return codes[struckCall + 1].LocalIndex();
    }

    private static bool IsReceivedDamageScaled(MapEvent mapEvent, PartyBase struckParty)
    {
        // Clients never simulate battle rounds (MapEventSimulationRoundPatch blocks them), so an active co-op session means server auto-resolve.
        if (ContainerProvider.TryGetContainer(out _))
            return struckParty.IsPlayerParty();

        // Patches stay applied after leaving a session (GameInterface.UnpatchAll is disabled), so single player rounds still reach this.
        return mapEvent.IsPlayerSimulation && struckParty == PartyBase.MainParty;
    }
}
