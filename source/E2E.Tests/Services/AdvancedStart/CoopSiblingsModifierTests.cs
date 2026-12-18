using E2E.Tests.Environment;
using E2E.Tests.Environment.Instance;
using E2E.Tests.Util;
using GameInterface.Configuration;
using GameInterface.Services.AdvancedStart;
using GameInterface.Services.Heroes;
using HarmonyLib;
using Helpers;
using Moq;
using System.Reflection;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using Xunit.Abstractions;

namespace E2E.Tests.Services.AdvancedStart;

public class CoopSiblingsModifierTests : IDisposable
{
    private const string WandererTitle = "the Smith";
    private const int HeroAge = 20;
    // Ages run up to a year past the whole-year gap.
    private const int FractionalAgeSlack = 1;
    // A lord's skills, far above the player's, make a hero about level 14.
    private const int TemplateOneHanded = 200;
    private const int TemplateBow = 100;
    private const int PlayerOneHanded = 60;
    private const int TemplateLevelBound = 10;

    private E2ETestEnvironment TestEnvironment { get; }

    public CoopSiblingsModifierTests(ITestOutputHelper output)
    {
        TestEnvironment = new E2ETestEnvironment(output);
    }

    public void Dispose() => TestEnvironment.Dispose();

    [Fact]
    public void Run_GivesDeadParentsAndOutfittedAdultSiblings_OnEveryMachine()
    {
        using var clock = new MapClockScope();
        using var nativeState = new NativeHeroStateScope();
        var server = TestEnvironment.Server;
        string partyId = TestEnvironment.CreateRegisteredObject<MobileParty>();
        string playerBattleBodyId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        string battleBodyId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        string townsmanBodyId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        string townswomanBodyId = TestEnvironment.CreateRegisteredObject<ItemObject>();
        string? heroId = null;

        server.Call(() =>
        {
            Assert.True(server.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
            var hero = party.LeaderHero;
            Assert.True(server.ObjectManager.TryGetId(hero, out heroId));
            hero.SetBirthDay(HeroHelper.GetRandomBirthDayForAge(HeroAge));
            foreach (var skill in Skills.All) hero.SetSkillValue(skill, 0);
            hero.SetSkillValue(DefaultSkills.OneHanded, PlayerOneHanded);

            hero.BattleEquipment[EquipmentIndex.Body] = new EquipmentElement(SetUpBodyArmor(server, playerBattleBodyId, hero.Culture, 500));
            hero.BattleEquipment[EquipmentIndex.Horse] = new EquipmentElement(CreateHorse(hero.Culture, 500));
            var cultureItems = new MBList<ItemObject>
            {
                SetUpBodyArmor(server, battleBodyId, hero.Culture, 100), CreateHorse(hero.Culture, 100),
            };
            var culture = hero.Culture;
            var (previousTownsman, previousTownswoman) = (culture.Townsman, culture.Townswoman);
            culture.Townsman = CreateTownsfolk(SetUpBodyArmor(server, townsmanBodyId, culture, 50));
            culture.Townswoman = CreateTownsfolk(SetUpBodyArmor(server, townswomanBodyId, culture, 50));

            var relativeCreator = server.Resolve<IRelativeCreator>();
            var templates = new Mock<IRelativeCreator>();
            templates.Setup(creator => creator.GetLordTemplates(hero.Culture))
                .Returns(new List<CharacterObject> { CreateTemplate(hero.Culture, isFemale: false) });
            templates.Setup(creator => creator.GetFemaleWandererTemplates(hero.Culture))
                .Returns(new List<CharacterObject> { CreateTemplate(hero.Culture, isFemale: true) });
            templates.Setup(creator => creator.CreateRelative(It.IsAny<Hero>(), It.IsAny<List<CharacterObject>>(), It.IsAny<int>()))
                .Returns<Hero, List<CharacterObject>, int>(relativeCreator.CreateRelative);

            var previousItems = Campaign.Current.AllItems;
            Campaign.Current.AllItems = cultureItems;
            try
            {
                new CoopSiblingsModifier(templates.Object, server.Resolve<ISiblingEquipmentPicker>())
                    .Run(hero, AdvancedStartConfigData.SiblingsCap);
            }
            finally
            {
                Campaign.Current.AllItems = previousItems;
                (culture.Townsman, culture.Townswoman) = (previousTownsman, previousTownswoman);
            }
        }, WithoutObituary);
        server.PumpGameThread();
        TestEnvironment.FlushCoalescer();
        foreach (var client in TestEnvironment.Clients) client.PumpGameThread();

        foreach (var instance in TestEnvironment.Clients.Append(server))
            instance.Call(() => AssertSiblings(instance, instance == server, heroId!, partyId, battleBodyId, townsmanBodyId, townswomanBodyId));
    }

    private static void AssertSiblings(EnvironmentInstance instance, bool isServer, string heroId, string partyId,
        string battleBodyId, string townsmanBodyId, string townswomanBodyId)
    {
        Assert.True(instance.ObjectManager.TryGetObject<Hero>(heroId, out var hero));
        Assert.True(instance.ObjectManager.TryGetObject<MobileParty>(partyId, out var party));
        Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(battleBodyId, out var battleBody));
        Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(townsmanBodyId, out var townsmanBody));
        Assert.True(instance.ObjectManager.TryGetObject<ItemObject>(townswomanBodyId, out var townswomanBody));

        Assert.NotNull(hero.Father);
        Assert.NotNull(hero.Mother);
        Assert.False(hero.Father.IsFemale);
        Assert.True(hero.Mother.IsFemale);
        Assert.DoesNotContain(WandererTitle, hero.Mother.Name.ToString());
        // The mother comes from a wanderer template, which vanilla would give the template's own age.
        foreach (var parent in new[] { hero.Father, hero.Mother })
        {
            Assert.False(parent.IsAlive);
            Assert.InRange(parent.Age, HeroAge + CoopSiblingsModifier.MinParentAgeGap,
                HeroAge + CoopSiblingsModifier.MaxParentAgeGap + FractionalAgeSlack);
        }

        var siblings = party.MemberRoster.GetTroopRoster()
            .Select(element => element.Character.HeroObject)
            .Where(member => member != null && member != hero)
            .ToList();
        Assert.Equal(AdvancedStartConfigData.SiblingsCap, siblings.Count);

        int adultAge = Campaign.Current.Models.AgeModel.HeroComesOfAge;
        foreach (var sibling in siblings)
        {
            Assert.Same(hero.Father, sibling.Father);
            Assert.Same(hero.Mother, sibling.Mother);
            Assert.Same(hero.Clan, sibling.Clan);
            Assert.DoesNotContain(WandererTitle, sibling.Name.ToString());
            Assert.Equal(Hero.CharacterStates.Active, sibling.HeroState);
            Assert.InRange(sibling.Age, adultAge, HeroAge + CoopSiblingsModifier.MaxSiblingAgeGap + FractionalAgeSlack);
            Assert.Same(party, sibling.PartyBelongedTo);
            Assert.Same(battleBody, sibling.BattleEquipment[EquipmentIndex.Body].Item);
            // The templates have no riding skill.
            Assert.True(sibling.BattleEquipment[EquipmentIndex.Horse].IsEmpty);
            Assert.Same(sibling.IsFemale ? townswomanBody : townsmanBody, sibling.CivilianEquipment[EquipmentIndex.Body].Item);
            Assert.InRange(sibling.Level, 1, TemplateLevelBound);
            // The E2E campaign leaves skills out of the object manager, so their values never reach the clients here.
            if (!isServer) continue;

            Assert.True(sibling.GetSkillValue(DefaultSkills.Bow) > hero.GetSkillValue(DefaultSkills.Bow));
            // Spread like the template's, which is better with a sword than a bow.
            Assert.True(sibling.GetSkillValue(DefaultSkills.OneHanded) > sibling.GetSkillValue(DefaultSkills.Bow));
            int playerTotal = Skills.All.Sum(hero.GetSkillValue);
            // Rounding down takes up to a point from each of the template's two skills.
            int minTotal = (int)(playerTotal * CoopSiblingsModifier.MinSkillShare) - 2;
            Assert.InRange(Skills.All.Sum(sibling.GetSkillValue), minTotal, playerTotal);
        }
    }

    private static ItemObject SetUpBodyArmor(EnvironmentInstance server, string itemId, CultureObject culture, int value)
    {
        Assert.True(server.ObjectManager.TryGetObject<ItemObject>(itemId, out var item));
        item.Type = ItemObject.ItemTypeEnum.BodyArmor;
        item.Culture = culture;
        item.Value = value;
        return item;
    }

    private static ItemObject CreateHorse(CultureObject culture, int value) => new ItemObject($"horse_{value}")
    {
        Type = ItemObject.ItemTypeEnum.Horse,
        Culture = culture,
        Value = value,
        ItemComponent = new HorseComponent { IsRideable = true },
    };

    private static CharacterObject CreateTownsfolk(ItemObject body)
    {
        var outfit = new Equipment(Equipment.EquipmentType.Civilian);
        outfit[EquipmentIndex.Body] = new EquipmentElement(body);
        var roster = new MBEquipmentRoster();
        roster._equipments.Add(outfit);
        var townsfolk = GameObjectCreator.CreateInitializedObject<CharacterObject>();
        townsfolk._equipmentRoster = roster;
        return townsfolk;
    }

    private static CharacterObject CreateTemplate(CultureObject culture, bool isFemale)
    {
        var template = GameObjectCreator.CreateInitializedObject<CharacterObject>();
        template.Culture = culture;
        template.IsFemale = isFemale;
        template.IsTemplate = true;
        template.DefaultCharacterSkills.Skills.SetPropertyValue(DefaultSkills.OneHanded, TemplateOneHanded);
        template.DefaultCharacterSkills.Skills.SetPropertyValue(DefaultSkills.Bow, TemplateBow);
        // Like the real picks, men from lord templates and women from wanderer templates titled after their trade.
        template._occupation = isFemale ? Occupation.Wanderer : Occupation.Lord;
        if (isFemale)
        {
            template._basicName = new TextObject("{FIRSTNAME} " + WandererTitle);
            // A young adult like the real wanderer templates, whose age vanilla would use instead of the one asked for.
            template._age = 22;
        }
        return template;
    }

    // The obituary needs the encyclopedia, which the E2E campaign does not load.
    private static IEnumerable<MethodBase> WithoutObituary => new[]
    {
        AccessTools.Method(typeof(KillCharacterAction), nameof(KillCharacterAction.CreateObituary)),
    };
}
