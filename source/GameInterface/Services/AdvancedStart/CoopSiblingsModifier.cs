using GameInterface.Configuration;
using GameInterface.Services.Heroes;
using SandBox.AdvancedStartOptions;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace GameInterface.Services.AdvancedStart;

/// <summary>
/// Gives a joining player a number of adult brothers and sisters in their party. Bannerlord only counts heroes as
/// siblings when they share a parent, and a joining hero has none, so the player first gets a dead father and mother.
/// </summary>
internal sealed class CoopSiblingsModifier : IAdvancedStartModifier
{
    // Both ids name this option's text in global_strings.xml.
    private const string SiblingsOptionId = "CoopSiblings";
    private const string CategoryId = "coop";

    // Years either side of the player's age.
    internal const int MaxSiblingAgeGap = 8;
    // Years older than the player.
    internal const int MinParentAgeGap = 28;
    internal const int MaxParentAgeGap = 36;
    internal const float MinSkillShare = 0.5f;

    private readonly IRelativeCreator relativeCreator;
    private readonly ISiblingEquipmentPicker equipmentPicker;

    public CoopSiblingsModifier(IRelativeCreator relativeCreator, ISiblingEquipmentPicker equipmentPicker)
    {
        this.relativeCreator = relativeCreator;
        this.equipmentPicker = equipmentPicker;
    }

    public string OptionId => SiblingsOptionId;

    public int GetLimit(AdvancedStartConfigData config) =>
        MBMath.ClampInt(config?.MaxSiblings ?? AdvancedStartConfigData.DefaultMaxSiblings, 0, AdvancedStartConfigData.SiblingsCap);

    public AdvancedStartOption CreateOption(int limit) =>
        new IntAdvancedStartOption(SiblingsOptionId, CategoryId, minValue: 0, maxValue: limit, onCondition: null);

    public void Run(Hero hero, int value)
    {
        // Looked up before anything is created, so a culture missing any leaves the hero untouched.
        var maleTemplates = relativeCreator.GetLordTemplates(hero.Culture);
        var femaleTemplates = relativeCreator.GetFemaleWandererTemplates(hero.Culture);
        var townsman = GetTownsfolk(hero.Culture, isFemale: false);
        var townswoman = GetTownsfolk(hero.Culture, isFemale: true);

        if (hero.Father == null) hero.Father = CreateDeadParent(hero, maleTemplates);
        if (hero.Mother == null) hero.Mother = CreateDeadParent(hero, femaleTemplates);

        for (int i = 0; i < value; i++)
        {
            bool isFemale = MBRandom.RandomFloat < 0.5f;
            var sibling = CreateSibling(hero, isFemale ? femaleTemplates : maleTemplates);
            ScaleSkills(sibling, hero);
            equipmentPicker.Outfit(sibling, hero, isFemale ? townswoman : townsman);
            AddHeroToPartyAction.Apply(sibling, hero.PartyBelongedTo);
        }
    }

    private static CharacterObject GetTownsfolk(CultureObject culture, bool isFemale)
    {
        var townsfolk = isFemale ? culture.Townswoman : culture.Townsman;
        if (townsfolk?.RandomCivilianEquipment == null)
            throw new InvalidOperationException($"Culture {culture.StringId} has no {(isFemale ? "townswoman" : "townsman")} with a civilian outfit to dress a sibling in");

        return townsfolk;
    }

    private Hero CreateDeadParent(Hero hero, List<CharacterObject> templates)
    {
        int parentAge = (int)hero.Age + MBRandom.RandomInt(MinParentAgeGap, MaxParentAgeGap + 1);
        var parent = relativeCreator.CreateRelative(hero, templates, parentAge);

        // Forced, since a hero the campaign options keep alive would otherwise refuse to die.
        KillCharacterAction.ApplyInternal(parent, null, KillCharacterAction.KillCharacterActionDetail.DiedOfOldAge,
            showNotification: false, isForced: true);
        return parent;
    }

    private Hero CreateSibling(Hero hero, List<CharacterObject> templates)
    {
        int ageGap = MBRandom.RandomInt(-MaxSiblingAgeGap, MaxSiblingAgeGap + 1);
        int adultAge = Campaign.Current.Models.AgeModel.HeroComesOfAge;
        int siblingAge = Math.Max(adultAge, (int)hero.Age + ageGap);

        var sibling = relativeCreator.CreateRelative(hero, templates, siblingAge);
        sibling.Father = hero.Father;
        sibling.Mother = hero.Mother;
        sibling.ChangeState(Hero.CharacterStates.Active);
        return sibling;
    }

    // A lord template's skills far outclass a new character's, so the sibling keeps their spread at a share of the player's total.
    private static void ScaleSkills(Hero sibling, Hero player)
    {
        // Perks are cleared per skill the hero has, so before any skill drops to 0.
        sibling.ClearPerks();

        float share = MBRandom.RandomFloatRanged(MinSkillShare, 1f);
        float scale = SkillScale(player.HeroDeveloper.GetTotalSkillPoints(), sibling.HeroDeveloper.GetTotalSkillPoints(), share);
        foreach (var skill in Skills.All)
            sibling.SetSkillValue(skill, (int)(sibling.GetSkillValue(skill) * scale));

        // Level, attributes and focus still match the template's skills, so rebuild them from the scaled ones.
        var developer = sibling.HeroDeveloper;
        developer.ClearFocuses();
        sibling.ClearAttributes();
        developer.ClearHeroLevel();
        developer.InitializeHeroDeveloper();
    }

    // Never above the template's own skills.
    internal static float SkillScale(int playerTotal, int templateTotal, float share) =>
        templateTotal == 0 ? 0 : Math.Min(1f, playerTotal * share / templateTotal);
}
