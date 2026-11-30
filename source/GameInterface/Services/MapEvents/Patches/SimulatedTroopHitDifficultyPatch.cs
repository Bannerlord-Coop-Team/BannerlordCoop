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

    private static readonly MethodInfo IsPlayerSimulationGetter =
        AccessTools.PropertyGetter(typeof(MapEvent), nameof(MapEvent.IsPlayerSimulation));
    private static readonly MethodInfo MainPartyGetter =
        AccessTools.PropertyGetter(typeof(PartyBase), nameof(PartyBase.MainParty));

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

    private readonly record struct DifficultyCheck(
        CodeInstruction SimulationCall,
        CodeInstruction SimulationSkipBranch,
        CodeInstruction MainPartyCall,
        CodeInstruction MainPartySkipBranch);

    private static DifficultyCheck FindDifficultyCheck(List<CodeInstruction> codes)
    {
        int struckPartyLocal = FindStruckPartyLocal(codes);
        var matches = new List<DifficultyCheck>();
        for (int start = 0; start + DifficultyCheckLength <= codes.Count; start++)
        {
            if (TryMatchDifficultyCheck(codes, start, struckPartyLocal, out var check))
                matches.Add(check);
        }
        if (matches.Count != 1)
            throw new InvalidOperationException($"Expected one player damage difficulty check in {Target}, found {matches.Count}.");

        var match = matches[0];
        if (match.SimulationCall.labels.Count != 0 || match.SimulationSkipBranch.labels.Count != 0)
            throw new InvalidOperationException($"Removed difficulty-check instructions carry branch labels in {Target}.");

        return match;
    }

    private static bool TryMatchDifficultyCheck(List<CodeInstruction> codes, int start, int struckPartyLocal,
        out DifficultyCheck check)
    {
        check = default;
        if (!codes[start].IsLdarg(0)) return false;

        var simulationCall = codes[start + 1];
        if (!simulationCall.Calls(IsPlayerSimulationGetter)) return false;

        var simulationSkip = codes[start + 2];
        if (simulationSkip.opcode != OpCodes.Brfalse && simulationSkip.opcode != OpCodes.Brfalse_S)
            return false;

        var struckPartyLoad = codes[start + 3];
        if (!struckPartyLoad.IsLdloc() || struckPartyLoad.LocalIndex() != struckPartyLocal)
            return false;

        var mainPartyCall = codes[start + 4];
        if (!mainPartyCall.Calls(MainPartyGetter)) return false;

        var mainPartySkip = codes[start + 5];
        if (mainPartySkip.opcode != OpCodes.Bne_Un && mainPartySkip.opcode != OpCodes.Bne_Un_S)
            return false;

        // Both branches must skip the same block before we replace them with one brfalse.
        if (simulationSkip.operand is not Label simulationSkipLabel || mainPartySkip.operand is not Label mainPartySkipLabel)
            return false;

        if (!codes.Any(code => code.labels.Contains(simulationSkipLabel) && code.labels.Contains(mainPartySkipLabel)))
            return false;

        check = new DifficultyCheck(simulationCall, simulationSkip, mainPartyCall, mainPartySkip);
        return true;
    }

    // Vanilla repeats the check on the striker for OnPlayerPartyKnockedOrKilledTroop. Match the struck party's local,
    // which comes from the second GetAllocatedTroopParty call.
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
