using GameInterface.Configuration;
using GameInterface.Services.Heroes;
using SandBox.AdvancedStartOptions;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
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

    private readonly IRelativeCreator relativeCreator;

    public CoopSiblingsModifier(IRelativeCreator relativeCreator)
    {
        this.relativeCreator = relativeCreator;
    }

    public string OptionId => SiblingsOptionId;

    public int GetLimit(AdvancedStartConfigData config) =>
        MBMath.ClampInt(config?.MaxSiblings ?? AdvancedStartConfigData.DefaultMaxSiblings, 0, AdvancedStartConfigData.SiblingsCap);

    public AdvancedStartOption CreateOption(int limit) =>
        new IntAdvancedStartOption(SiblingsOptionId, CategoryId, minValue: 0, maxValue: limit, onCondition: null);

    public void Run(Hero hero, int value)
    {
        // Both looked up before anything is created, so a culture missing either leaves the hero untouched.
        var maleTemplates = relativeCreator.GetLordTemplates(hero.Culture);
        var femaleTemplates = relativeCreator.GetFemaleWandererTemplates(hero.Culture);

        GiveSiblings(hero, value, maleTemplates, femaleTemplates);
    }

    /// <summary>Gives <paramref name="hero"/> dead parents if they have none, then <paramref name="count"/> adult
    /// siblings in their party, made from the given templates.</summary>
    internal void GiveSiblings(Hero hero, int count, List<CharacterObject> maleTemplates, List<CharacterObject> femaleTemplates)
    {
        if (hero.Father == null) hero.Father = CreateDeadParent(hero, maleTemplates);
        if (hero.Mother == null) hero.Mother = CreateDeadParent(hero, femaleTemplates);

        for (int i = 0; i < count; i++)
        {
            bool isFemale = MBRandom.RandomFloat < 0.5f;
            var sibling = CreateSibling(hero, isFemale ? femaleTemplates : maleTemplates);
            AddHeroToPartyAction.Apply(sibling, hero.PartyBelongedTo);
        }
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
}
