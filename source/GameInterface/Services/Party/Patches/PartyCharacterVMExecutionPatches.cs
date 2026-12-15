using HarmonyLib;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace GameInterface.Services.Party.Patches;

/// <summary>
/// Shows the party screen's execute button on regular prisoners when the host allows executing them.
/// </summary>
[HarmonyPatch(typeof(PartyCharacterVM))]
internal class PartyCharacterVMExecutionPatches
{
    /// <summary>
    /// The execute button's visibility is bound to <see cref="PartyCharacterVM.IsHeroPrisonerOfPlayer"/>,
    /// which vanilla sets only for heroes.
    /// </summary>
    [HarmonyPatch(MethodType.Constructor,
        typeof(PartyScreenLogic),
        typeof(PartyVM),
        typeof(TroopRoster),
        typeof(int),
        typeof(PartyScreenLogic.TroopType),
        typeof(PartyScreenLogic.PartyRosterSide),
        typeof(bool))]
    [HarmonyPostfix]
    private static void ConstructorPostfix(PartyCharacterVM __instance)
    {
        var character = __instance.Character;
        if (!__instance.IsPrisonerOfPlayer || character == null || character.IsHero) return;
        if (!ContainerProvider.TryResolve<IRegularPrisonerExecutor>(out var executor) || !executor.IsEnabled) return;

        __instance.IsHeroPrisonerOfPlayer = true;
    }

    /// <summary>
    /// Vanilla's confirmation is a hero execution scene, which a regular troop cannot have,
    /// so ask with a plain inquiry instead.
    /// </summary>
    [HarmonyPatch(nameof(PartyCharacterVM.ExecuteExecuteTroop))]
    [HarmonyPrefix]
    private static bool ExecuteExecuteTroopPrefix(PartyCharacterVM __instance)
    {
        var character = __instance.Character;
        if (character == null || character.IsHero) return true;
        if (!__instance.IsExecutable) return false;

        var logic = __instance._partyScreenLogic;
        var side = __instance.Side;
        var type = __instance.Type;

        var question = new TextObject("{=Yc4xzip6}Do you want to execute {NAME}?");
        question.SetTextVariable("NAME", character.Name);
        var warning = new TextObject("{=ZwjHn603}You will not be able to undo this action.");
        var title = new TextObject("{=Fa16r8MN}Execute Prisoner").ToString();

        InformationManager.ShowInquiry(new InquiryData(
            title,
            $"{question}\n\n{warning}",
            true,
            true,
            title,
            new TextObject("{=N0MCVBXb}Forget It").ToString(),
            () =>
            {
                var command = new PartyScreenLogic.PartyCommand();
                command.FillForExecuteTroop(side, type, character);
                logic.AddCommand(command);
            },
            null));

        return false;
    }
}
