using TaleWorlds.Localization;

namespace GameInterface.Services.Villages;

/// <summary>
/// Village text used from more than one place. Unrendered, so each caller renders on the game thread.
/// </summary>
public static class VillageTexts
{
    public static TextObject NothingLeftToGive => new TextObject("{=str_coop_village_nothing_left_to_give}The village has nothing left to give.");
}
