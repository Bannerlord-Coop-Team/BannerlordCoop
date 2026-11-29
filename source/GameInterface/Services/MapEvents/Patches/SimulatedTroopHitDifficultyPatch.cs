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
        var (checkIndex, mainPartyCall, mainPartySkipBranch) = FindDifficultyCheck(codes);
        var isReceivedDamageScaled = AccessTools.Method(typeof(SimulatedTroopHitDifficultyPatch), nameof(IsReceivedDamageScaled));

        // Keep ldarg.0 and ldloc struckParty as IsReceivedDamageScaled's arguments, and reuse bne.un's skip label.
        mainPartyCall.opcode = OpCodes.Call;
        mainPartyCall.operand = isReceivedDamageScaled;
        mainPartySkipBranch.opcode = OpCodes.Brfalse;
        codes.RemoveRange(checkIndex, 2);
        return codes;
    }

    private static (int CheckIndex, CodeInstruction MainPartyCall, CodeInstruction MainPartySkipBranch) FindDifficultyCheck(
        List<CodeInstruction> codes)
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

        int struckPartyLocal = FindStruckPartyLocal(codes);
        bool isSimulationSkipBranch = simulationSkipBranch.opcode == OpCodes.Brfalse || simulationSkipBranch.opcode == OpCodes.Brfalse_S;
        bool isMainPartySkipBranch = mainPartySkipBranch.opcode == OpCodes.Bne_Un || mainPartySkipBranch.opcode == OpCodes.Bne_Un_S;

        if (!codes[i - 1].IsLdarg(0)
            || !isSimulationSkipBranch
            || !mainPartyCall.Calls(mainParty)
            || !isMainPartySkipBranch
            || simulationCall.labels.Count != 0
            || simulationSkipBranch.labels.Count != 0)
            throw new InvalidOperationException("The player damage difficulty check IL shape changed in MapEvent.SimulateSingleTroopHit.");

        if (!LoadsStruckParty(struckPartyLoad, struckPartyLocal))
            throw new InvalidOperationException("The player damage difficulty check no longer tests the struck party in MapEvent.SimulateSingleTroopHit.");

        bool sameSkipTarget = simulationSkipBranch.operand is Label simulationSkip
            && mainPartySkipBranch.operand is Label mainPartySkip
            && codes.Any(code => code.labels.Contains(simulationSkip) && code.labels.Contains(mainPartySkip));
        if (!sameSkipTarget)
            throw new InvalidOperationException("The player damage difficulty check branches no longer share a skip target in MapEvent.SimulateSingleTroopHit.");

        return (i, mainPartyCall, mainPartySkipBranch);
    }

    // Vanilla resolves striker party then struck party via MapEventSide.GetAllocatedTroopParty.
    private static int FindStruckPartyLocal(List<CodeInstruction> codes)
    {
        var getAllocatedTroopParty = AccessTools.Method(typeof(MapEventSide), nameof(MapEventSide.GetAllocatedTroopParty));
        int strikerCall = codes.FindIndex(instruction => instruction.Calls(getAllocatedTroopParty));
        if (strikerCall < 0)
            throw new InvalidOperationException("Failed to find the struck party local in MapEvent.SimulateSingleTroopHit.");

        int struckCall = codes.FindIndex(strikerCall + 1, instruction => instruction.Calls(getAllocatedTroopParty));
        if (struckCall < 0
            || struckCall + 1 >= codes.Count
            || !codes[struckCall + 1].IsStloc())
            throw new InvalidOperationException("Failed to find the struck party local in MapEvent.SimulateSingleTroopHit.");

        return codes[struckCall + 1].LocalIndex();
    }

    private static bool LoadsStruckParty(CodeInstruction instruction, int struckPartyLocal) =>
        instruction.IsLdloc()
        && instruction.opcode != OpCodes.Ldloca
        && instruction.opcode != OpCodes.Ldloca_S
        && instruction.LocalIndex() == struckPartyLocal;

    private static bool IsReceivedDamageScaled(MapEvent mapEvent, PartyBase struckParty)
    {
        // The server has no MainParty and scales every player party while a co-op session scope is active.
        // Leaving an in-process host session clears the container while ModInformation.IsServer and patches remain active.
        if (ModInformation.IsServer && ContainerProvider.TryGetContainer(out _))
            return struckParty.IsPlayerParty();

        // Patches stay applied after leaving a session (GameInterface.UnpatchAll is disabled), so single player rounds still reach this.
        return mapEvent.IsPlayerSimulation && struckParty == PartyBase.MainParty;
    }
}
