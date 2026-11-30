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

        int i = codes.FindIndex(instruction => instruction.Calls(isPlayerSimulation));
        if (i < 0)
            throw new InvalidOperationException("Failed to find the player damage difficulty check in MapEvent.SimulateSingleTroopHit.");

        if (i == 0 || i + 4 >= codes.Count)
            throw new InvalidOperationException("The player damage difficulty check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        var simulationCall = codes[i];
        var simulationSkipBranch = codes[i + 1];
        var struckPartyLoad = codes[i + 2];
        var mainPartyCall = codes[i + 3];
        var mainPartySkipBranch = codes[i + 4];

        bool isSimulationSkipBranch = simulationSkipBranch.opcode == OpCodes.Brfalse || simulationSkipBranch.opcode == OpCodes.Brfalse_S;
        bool isMainPartySkipBranch = mainPartySkipBranch.opcode == OpCodes.Bne_Un || mainPartySkipBranch.opcode == OpCodes.Bne_Un_S;

        if (!codes[i - 1].IsLdarg(0) || !isSimulationSkipBranch)
            throw new InvalidOperationException("The IsPlayerSimulation check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        if (!mainPartyCall.Calls(mainParty) || !isMainPartySkipBranch)
            throw new InvalidOperationException("The PartyBase.MainParty comparison IL shape changed in MapEvent.SimulateSingleTroopHit.");

        if (simulationCall.labels.Count != 0 || simulationSkipBranch.labels.Count != 0)
            throw new InvalidOperationException("Removed difficulty-check instructions carry branch labels in MapEvent.SimulateSingleTroopHit.");

        int struckPartyLocal = FindStruckPartyLocal(codes);
        if (!struckPartyLoad.IsLdloc() || struckPartyLoad.LocalIndex() != struckPartyLocal)
            throw new InvalidOperationException("The player damage difficulty check no longer tests the struck party in MapEvent.SimulateSingleTroopHit.");

        var simulationSkip = (Label)simulationSkipBranch.operand;
        var mainPartySkip = (Label)mainPartySkipBranch.operand;
        if (!codes.Any(code => code.labels.Contains(simulationSkip) && code.labels.Contains(mainPartySkip)))
            throw new InvalidOperationException("The player damage difficulty check branches no longer share a skip target in MapEvent.SimulateSingleTroopHit.");

        return (simulationCall, simulationSkipBranch, mainPartyCall, mainPartySkipBranch);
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
