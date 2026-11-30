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

/// <summary>Gives every player party on the server the player troops received damage multiplier in auto resolve, where
/// vanilla only checks <c>PartyBase.MainParty</c>. Uses a transpiler because the check sits mid-method.</summary>
[HarmonyPatch(typeof(MapEvent), nameof(MapEvent.SimulateSingleTroopHit))]
internal class SimulatedTroopHitDifficultyPatch
{
    private const string Target = nameof(MapEvent) + "." + nameof(MapEvent.SimulateSingleTroopHit);

    // Expected IL: if (IsPlayerSimulation && struckParty == PartyBase.MainParty) as
    // ldarg.0, call IsPlayerSimulation, brfalse skip, ldloc struckParty, call MainParty, bne.un skip.
    private const int DifficultyCheckLength = 6;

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
        var matches = Enumerable.Range(0, Math.Max(0, codes.Count - DifficultyCheckLength + 1))
            .Where(start => MatchesDifficultyCheck(codes, start, struckPartyLocal, isPlayerSimulation, mainParty))
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException($"Expected one player damage difficulty check in {Target}, found {matches.Length}.");

        int match = matches[0];
        var simulationCall = codes[match + 1];
        var simulationSkipBranch = codes[match + 2];
        var mainPartyCall = codes[match + 4];
        var mainPartySkipBranch = codes[match + 5];
        if (simulationCall.labels.Count != 0 || simulationSkipBranch.labels.Count != 0)
            throw new InvalidOperationException($"Removed difficulty-check instructions carry branch labels in {Target}.");

        return (simulationCall, simulationSkipBranch, mainPartyCall, mainPartySkipBranch);
    }

    private static bool MatchesDifficultyCheck(List<CodeInstruction> codes, int start, int struckPartyLocal,
        MethodInfo isPlayerSimulation, MethodInfo mainParty)
    {
        if (!codes[start].IsLdarg(0)) return false;
        if (!codes[start + 1].Calls(isPlayerSimulation)) return false;

        var simulationSkip = codes[start + 2];
        if (simulationSkip.opcode != OpCodes.Brfalse && simulationSkip.opcode != OpCodes.Brfalse_S)
            return false;

        var struckPartyLoad = codes[start + 3];
        if (!struckPartyLoad.IsLdloc() || struckPartyLoad.LocalIndex() != struckPartyLocal)
            return false;

        if (!codes[start + 4].Calls(mainParty)) return false;

        var mainPartySkip = codes[start + 5];
        if (mainPartySkip.opcode != OpCodes.Bne_Un && mainPartySkip.opcode != OpCodes.Bne_Un_S)
            return false;

        // Both branches must skip the same block before we replace them with one brfalse.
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
            throw new InvalidOperationException($"The striker's GetAllocatedTroopParty call was not found in {Target}.");

        int struckCall = codes.FindIndex(strikerCall + 1, instruction => instruction.Calls(getAllocatedTroopParty));
        if (struckCall < 0)
            throw new InvalidOperationException($"The struck party's GetAllocatedTroopParty call was not found in {Target}.");

        if (struckCall + 1 >= codes.Count || !codes[struckCall + 1].IsStloc())
            throw new InvalidOperationException($"The struck party's GetAllocatedTroopParty result is no longer stored in a local in {Target}.");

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
