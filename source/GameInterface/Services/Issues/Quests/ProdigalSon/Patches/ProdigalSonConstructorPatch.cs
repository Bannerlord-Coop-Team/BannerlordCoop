using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements.Locations;
using Issue = SandBox.Issues.ProdigalSonIssueBehavior.ProdigalSonIssue;

namespace GameInterface.Services.Issues.Quests.ProdigalSon.Patches;

/// <summary>Keep the native reservation and its localized name, but only disable the son on the server.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Issue), MethodType.Constructor, new[] { typeof(Hero), typeof(Hero), typeof(Hero) })]
internal class ProdigalSonConstructorPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var disable = AccessTools.Method(typeof(DisableHeroAction), nameof(DisableHeroAction.Apply));
        var selections = 0;
        var disables = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(disable))
            {
                disables++;
                yield return CodeInstruction.Call(typeof(ProdigalSonConstructorPatch), nameof(DisableOnServer)).MoveLabelsFrom(instruction);
                continue;
            }

            yield return instruction;
            if (instruction.operand is MethodInfo method && method.DeclaringType == typeof(Enumerable) &&
                method.Name == nameof(Enumerable.FirstOrDefault) && method.ReturnType == typeof(Location))
            {
                selections++;
                yield return CodeInstruction.Call(typeof(ProdigalSonConstructorPatch), nameof(SelectHouse));
            }
        }

        if (selections != 1 || disables != 1)
            throw new InvalidOperationException($"Expected one house selection and one disable, found {selections} and {disables}");
    }

    private static Location SelectHouse(Location localHouse)
    {
        if (ModInformation.IsServer ||
            !ContainerProvider.TryResolve<ProdigalSonCreationCaptureStrategy>(out var creation)) return localHouse;

        return creation.CapturedHouse;
    }

    private static void DisableOnServer(Hero son)
    {
        if (!ModInformation.IsServer) return;

        // An existing hall entry would make BeforeMissionOpened skip both the son and the thugs.
        son.CurrentSettlement?.LocationComplex?.RemoveCharacterIfExists(son);
        DisableHeroAction.Apply(son);
    }
}
