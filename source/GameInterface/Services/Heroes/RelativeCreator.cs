using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace GameInterface.Services.Heroes;

/// <summary>Makes new lords to be relatives of an existing hero. The caller sets how they're related.</summary>
public interface IRelativeCreator
{
    /// <summary>The culture's lord templates, which are all male. Throws when it has none.</summary>
    List<CharacterObject> GetLordTemplates(CultureObject culture);

    /// <summary>The culture's female wanderer templates, for women, preferably ones no living wanderer uses. Throws
    /// when it has none.</summary>
    List<CharacterObject> GetFemaleWandererTemplates(CultureObject culture);

    /// <summary>Server, game thread: creates a lord of this age in the hero's clan from a random template.</summary>
    Hero CreateRelative(Hero hero, List<CharacterObject> templates, int age);
}

/// <inheritdoc cref="IRelativeCreator"/>
internal class RelativeCreator : IRelativeCreator
{
    public List<CharacterObject> GetLordTemplates(CultureObject culture)
    {
        var templates = culture.LordTemplates.Where(template => template != null).ToList();
        if (templates.Count == 0)
            throw new InvalidOperationException($"Culture {culture.StringId} has no lord templates to make a relative from");

        return templates;
    }

    public List<CharacterObject> GetFemaleWandererTemplates(CultureObject culture)
    {
        var templates = CharacterObject.All
            .Where(character => character.IsTemplate && character.IsFemale &&
                                character.Occupation == Occupation.Wanderer && character.Culture == culture)
            .ToList();
        if (templates.Count == 0)
            throw new InvalidOperationException($"Culture {culture.StringId} has no female wanderer templates to make a relative from");

        // Making a lord from a living wanderer's template drops it from the server's live wanderer templates and lets a
        // second wanderer spawn from it. Reused once all are taken, as co-op's wanderer spawning does.
        var usedTemplates = new HashSet<CharacterObject>(
            Hero.AllAliveHeroes.Where(hero => hero.IsWanderer).Select(hero => hero.Template));
        var freeTemplates = templates.Where(template => !usedTemplates.Contains(template)).ToList();
        return freeTemplates.Count > 0 ? freeTemplates : templates;
    }

    public Hero CreateRelative(Hero hero, List<CharacterObject> templates, int age)
    {
        var template = templates[MBRandom.RandomInt(templates.Count)];
        var relative = HeroCreator.CreateSpecialHero(template, hero.HomeSettlement, hero.Clan, age: age);
        // Vanilla ignores the age for a wanderer template and uses the template's own, so set it again.
        relative.SetBirthDay(HeroHelper.GetRandomBirthDayForAge(age));
        relative.SetNewOccupation(Occupation.Lord);

        // Vanilla names a wanderer after its template, like "the Smith", so name them again as a lord.
        var (firstName, fullName) = Campaign.Current.Models.HeroCreationModel.GenerateFirstAndFullName(relative);
        relative.SetName(fullName, firstName);
        return relative;
    }
}
