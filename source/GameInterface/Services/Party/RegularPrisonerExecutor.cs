using GameInterface.Configuration;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;

namespace GameInterface.Services.Party;

/// <summary>
/// Executes regular (non-hero) prisoners when the host allows it. Vanilla only executes heroes.
/// </summary>
internal interface IRegularPrisonerExecutor
{
    /// <summary>Like the other execution options, this one has no effect when hero executions are disabled.</summary>
    bool IsEnabled { get; }

    /// <summary>Vanilla's checks for heroes: a prisoner on the player's side, outside an encounter.</summary>
    bool CanExecute(PartyScreenLogic.TroopType troopType, CharacterObject character, PartyScreenLogic.PartyRosterSide side);

    /// <summary>Removes one prisoner of the given type, a healthy one while any are left.</summary>
    /// <returns>False when the roster no longer holds that prisoner.</returns>
    bool TryExecuteOne(TroopRoster prisonRoster, CharacterObject character);
}

/// <inheritdoc cref="IRegularPrisonerExecutor"/>
internal class RegularPrisonerExecutor : IRegularPrisonerExecutor
{
    public bool IsEnabled =>
        ModConfigProvider.ModOptions.EnableHeroExecutions &&
        ModConfigProvider.ModOptions.EnableRegularPrisonerExecutions;

    public bool CanExecute(
        PartyScreenLogic.TroopType troopType,
        CharacterObject character,
        PartyScreenLogic.PartyRosterSide side)
        => IsEnabled &&
           character?.IsHero == false &&
           troopType == PartyScreenLogic.TroopType.Prisoner &&
           side == PartyScreenLogic.PartyRosterSide.Right &&
           PlayerEncounter.Current == null;

    public bool TryExecuteOne(TroopRoster prisonRoster, CharacterObject character)
    {
        if (prisonRoster == null || character == null || character.IsHero) return false;

        int index = prisonRoster.FindIndexOfTroop(character);
        if (index < 0) return false;

        var element = prisonRoster.GetElementCopyAtIndex(index);
        // A depleted stack can stay in the roster when it was changed without removeDepleted.
        if (element.Number <= 0) return false;

        int woundedChange = element.Number > element.WoundedNumber ? 0 : -1;
        prisonRoster.AddToCounts(character, -1, woundedCount: woundedChange);
        return true;
    }
}
