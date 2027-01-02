using Common;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TaleWorlds.CampaignSystem;
using Quest = SandBox.Issues.NotableWantsDaughterFoundIssueBehavior.NotableWantsDaughterFoundIssueQuest;

namespace GameInterface.Services.Issues.Quests.NotableWantsDaughterFound.Patches;

/// <summary>The client constructor receives existing heroes. Only the server changes their family, visibility and culture.</summary>
[HarmonyPatchCategory(GameInterface.HARMONY_QUESTS_CATEGORY)]
[HarmonyPatch(typeof(Quest), MethodType.Constructor, new[] { typeof(string), typeof(Hero), typeof(CampaignTime), typeof(int), typeof(float) })]
internal class NotableWantsDaughterFoundConstructorPatch
{
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var father = AccessTools.PropertySetter(typeof(Hero), nameof(Hero.Father));
        var hidden = AccessTools.Field(typeof(Hero), nameof(Hero.HiddenInEncyclopedia));
        var culture = AccessTools.Field(typeof(Hero), nameof(Hero.Culture));
        var fathers = 0;
        var flags = 0;
        var cultures = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(father))
            {
                fathers++;
                yield return CodeInstruction.Call(typeof(NotableWantsDaughterFoundConstructorPatch), nameof(SetFather)).MoveLabelsFrom(instruction);
            }
            else if (instruction.StoresField(hidden))
            {
                flags++;
                yield return CodeInstruction.Call(typeof(NotableWantsDaughterFoundConstructorPatch), nameof(SetHidden)).MoveLabelsFrom(instruction);
            }
            else if (instruction.StoresField(culture))
            {
                cultures++;
                yield return CodeInstruction.Call(typeof(NotableWantsDaughterFoundConstructorPatch), nameof(SetCulture)).MoveLabelsFrom(instruction);
            }
            else yield return instruction;
        }

        if (fathers != 1 || flags != 2 || cultures != 1)
            throw new InvalidOperationException($"Expected one father, two hidden flags and one culture, found {fathers}, {flags}, {cultures}");
    }

    // The setter appends to Children even when the father is unchanged.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetFather(Hero daughter, Hero father)
    {
        if (ModInformation.IsServer) daughter.Father = father;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SetHidden(Hero hero, bool hidden)
    {
        if (ModInformation.IsServer) hero.HiddenInEncyclopedia = hidden;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void SetCulture(Hero hero, CultureObject culture)
    {
        if (ModInformation.IsServer) hero.Culture = culture;
    }
}
