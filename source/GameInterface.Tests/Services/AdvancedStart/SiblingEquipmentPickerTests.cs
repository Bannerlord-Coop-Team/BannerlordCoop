using GameInterface.Services.AdvancedStart;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.ItemObject;

namespace GameInterface.Tests.Services.AdvancedStart;

public class SiblingEquipmentPickerTests
{
    private const int HorseFamily = 1;
    private const int CamelFamily = 2;

    private static readonly EquipmentIndex[] WeaponSlots =
    {
        EquipmentIndex.Weapon0, EquipmentIndex.Weapon1, EquipmentIndex.Weapon2, EquipmentIndex.Weapon3,
    };

    private readonly BasicCultureObject culture = new BasicCultureObject();

    [Fact]
    public void PickEquipment_PicksOnlyMerchandiseOfTheSiblingsCultureTheyCanWear()
    {
        var wearable = CreateItem(ItemTypeEnum.BodyArmor, 300);
        var otherCulture = CreateItem(ItemTypeEnum.BodyArmor, 100);
        otherCulture.Culture = new BasicCultureObject();
        var notMerchandise = CreateItem(ItemTypeEnum.BodyArmor, 110);
        notMerchandise.NotMerchandise = true;
        var menOnly = CreateItem(ItemTypeEnum.BodyArmor, 120);
        menOnly.ItemFlags = ItemFlags.NotUsableByFemale;
        // Nothing is cheaper and she can't wear a copy of it, so the body slot takes the cheapest item she can wear.
        var playerBody = CreateItem(ItemTypeEnum.BodyArmor, 50);
        playerBody.ItemFlags = ItemFlags.NotUsableByFemale;
        var player = CreateEquipment((EquipmentIndex.Body, playerBody));

        var picks = SiblingEquipmentPicker.PickEquipment(player,
            new List<ItemObject> { otherCulture, notMerchandise, menOnly, wearable }, culture, isFemale: true, canRide: true, AnyWeaponSkill);

        Assert.Same(wearable, picks[(int)EquipmentIndex.Body].Item);
    }

    [Fact]
    public void PickEquipment_PicksGenericItemsWithNoCultureOrTheNeutralCulture()
    {
        var noCulture = CreateItem(ItemTypeEnum.BodyArmor, 100);
        noCulture.Culture = null;
        var neutral = CreateItem(ItemTypeEnum.LegArmor, 100);
        neutral.Culture = new BasicCultureObject { StringId = SiblingEquipmentPicker.NeutralCultureId };
        var player = CreateEquipment(
            (EquipmentIndex.Body, CreateItem(ItemTypeEnum.BodyArmor, 500)),
            (EquipmentIndex.Leg, CreateItem(ItemTypeEnum.LegArmor, 500)));

        var picks = Pick(player, new List<ItemObject> { noCulture, neutral });

        Assert.Same(noCulture, picks[(int)EquipmentIndex.Body].Item);
        Assert.Same(neutral, picks[(int)EquipmentIndex.Leg].Item);
    }

    [Theory]
    // The player wears armour, so the civilian body is left out and the body slot falls back to the player's.
    [InlineData(false, 500)]
    // The player wears town clothes, so the cheaper civilian body is allowed.
    [InlineData(true, 400)]
    public void PickEquipment_PicksCivilianClothingOnlyWhereThePlayerWearsItToo(bool playerBodyIsCivilian, int pickedBodyValue)
    {
        var civilianBody = CreateCivilianItem(ItemTypeEnum.BodyArmor, 400);
        var battleBody = CreateItem(ItemTypeEnum.BodyArmor, 600);
        var civilianBoots = CreateCivilianItem(ItemTypeEnum.LegArmor, 50);
        var civilianSword = CreateCivilianItem(ItemTypeEnum.OneHandedWeapon, 50);
        var playerBody = playerBodyIsCivilian
            ? CreateCivilianItem(ItemTypeEnum.BodyArmor, 500)
            : CreateItem(ItemTypeEnum.BodyArmor, 500);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 100)),
            (EquipmentIndex.Body, playerBody),
            (EquipmentIndex.Leg, CreateItem(ItemTypeEnum.LegArmor, 100)));

        var picks = Pick(player, new List<ItemObject> { civilianBody, battleBody, civilianBoots, civilianSword });

        Assert.Equal(pickedBodyValue, picks[(int)EquipmentIndex.Body].Item.Value);
        // Boots and weapons count whether or not they're civilian.
        Assert.Same(civilianBoots, picks[(int)EquipmentIndex.Leg].Item);
        Assert.Same(civilianSword, picks[(int)EquipmentIndex.Weapon0].Item);
    }

    [Fact]
    public void PickEquipment_GivesEachArmourSlotACheaperItemOfThePlayersType()
    {
        var cheaperBody = CreateItem(ItemTypeEnum.BodyArmor, 400);
        var cheaperBoots = CreateItem(ItemTypeEnum.LegArmor, 20);
        var player = CreateEquipment(
            (EquipmentIndex.Body, CreateItem(ItemTypeEnum.BodyArmor, 500)),
            (EquipmentIndex.Leg, CreateItem(ItemTypeEnum.LegArmor, 30)));
        var items = new List<ItemObject>
        {
            cheaperBody, CreateItem(ItemTypeEnum.BodyArmor, 600),
            cheaperBoots, CreateItem(ItemTypeEnum.HeadArmor, 10),
        };

        var picks = Pick(player, items);

        Assert.Same(cheaperBody, picks[(int)EquipmentIndex.Body].Item);
        Assert.Same(cheaperBoots, picks[(int)EquipmentIndex.Leg].Item);
        Assert.True(picks[(int)EquipmentIndex.Head].IsEmpty);
    }

    [Fact]
    public void PickEquipment_LeavesAnArmourSlotWithNothingCheaperEmpty_ExceptTheBodyWhichCopiesThePlayers()
    {
        var playerBody = CreateItem(ItemTypeEnum.BodyArmor, 100);
        var player = CreateEquipment(
            (EquipmentIndex.Head, CreateItem(ItemTypeEnum.HeadArmor, 100)),
            (EquipmentIndex.Body, playerBody),
            (EquipmentIndex.Leg, CreateItem(ItemTypeEnum.LegArmor, 50)));
        var items = new List<ItemObject>
        {
            CreateItem(ItemTypeEnum.BodyArmor, 300), CreateItem(ItemTypeEnum.LegArmor, 60),
            // Worth the same as the player's helmet, which isn't less.
            CreateItem(ItemTypeEnum.HeadArmor, 100), CreateItem(ItemTypeEnum.HandArmor, 1),
        };

        var picks = Pick(player, items);

        Assert.True(picks[(int)EquipmentIndex.Head].IsEmpty);
        Assert.Same(playerBody, picks[(int)EquipmentIndex.Body].Item);
        Assert.True(picks[(int)EquipmentIndex.Leg].IsEmpty);
        Assert.True(picks[(int)EquipmentIndex.Gloves].IsEmpty);
    }

    [Fact]
    public void PickEquipment_FillsSomeOfThePlayersWeaponSlotsWithTypesBySkill_FirstMelee_EachRangedWeaponFollowedByItsAmmo()
    {
        // Shields count as one-handed, as in vanilla. No polearm skill.
        int WeaponSkill(ItemObject item) => item.ItemType switch
        {
            ItemTypeEnum.OneHandedWeapon or ItemTypeEnum.Shield => 10,
            ItemTypeEnum.Bow or ItemTypeEnum.Crossbow or ItemTypeEnum.Thrown => 50,
            _ => 0,
        };
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 100)),
            (EquipmentIndex.Weapon1, CreateItem(ItemTypeEnum.Bow, 100)),
            (EquipmentIndex.Weapon2, CreateItem(ItemTypeEnum.Arrows, 100)),
            (EquipmentIndex.Weapon3, CreateItem(ItemTypeEnum.Shield, 100)));
        var items = new List<ItemObject>
        {
            CreateItem(ItemTypeEnum.OneHandedWeapon, 50), CreateItem(ItemTypeEnum.Polearm, 50),
            CreateItem(ItemTypeEnum.Bow, 50), CreateItem(ItemTypeEnum.Arrows, 50),
            CreateItem(ItemTypeEnum.Shield, 50), CreateItem(ItemTypeEnum.Thrown, 50),
            // A crossbow with no bolts cheap enough to load it.
            CreateItem(ItemTypeEnum.Crossbow, 50), CreateItem(ItemTypeEnum.Bolts, 150),
        };
        var weaponCounts = new HashSet<int>();
        var extraWeaponTypes = new List<ItemTypeEnum>();

        for (int i = 0; i < 200; i++)
        {
            var picks = Pick(player, items, weaponSkill: WeaponSkill);
            var weapons = WeaponSlots.Select(slot => picks[(int)slot].Item).Where(item => item != null).ToList();

            Assert.Equal(ItemTypeEnum.OneHandedWeapon, weapons[0].ItemType);
            for (int w = 0; w < weapons.Count; w++)
            {
                Assert.DoesNotContain(weapons[w].ItemType, new[] { ItemTypeEnum.Polearm, ItemTypeEnum.Crossbow });
                if (weapons[w].ItemType == ItemTypeEnum.Bow) Assert.Equal(ItemTypeEnum.Arrows, weapons[w + 1].ItemType);
                if (weapons[w].ItemType == ItemTypeEnum.Arrows) Assert.Equal(ItemTypeEnum.Bow, weapons[w - 1].ItemType);
            }

            weaponCounts.Add(weapons.Count);
            extraWeaponTypes.AddRange(weapons.Skip(1).Select(item => item.ItemType));
        }

        Assert.Equal(new[] { 1, 2, 3, 4 }, weaponCounts.OrderBy(count => count));
        Assert.Contains(ItemTypeEnum.Bow, extraWeaponTypes);
        // Bows are left out, since one can't take the last slot with no room for its ammo.
        int thrown = extraWeaponTypes.Count(type => type == ItemTypeEnum.Thrown);
        int oneHanded = extraWeaponTypes.Count(type => type == ItemTypeEnum.OneHandedWeapon || type == ItemTypeEnum.Shield);
        Assert.True(thrown > oneHanded, $"{thrown} thrown against {oneHanded} one-handed");
    }

    [Fact]
    public void PickEquipment_GivesAtMostOneShield_WhenShieldsAreTheOnlyExtraTheSiblingHasSkillFor()
    {
        int WeaponSkill(ItemObject item) => item.ItemType == ItemTypeEnum.Shield ? 10 : 0;
        var player = CreateEquipment(WeaponSlots.Select(slot => (slot, CreateItem(ItemTypeEnum.OneHandedWeapon, 100))).ToArray());
        var items = new List<ItemObject> { CreateItem(ItemTypeEnum.OneHandedWeapon, 50), CreateItem(ItemTypeEnum.Shield, 50) };
        var shieldCounts = new HashSet<int>();

        for (int i = 0; i < 100; i++)
        {
            var picks = Pick(player, items, weaponSkill: WeaponSkill);
            shieldCounts.Add(WeaponSlots.Count(slot => picks[(int)slot].Item?.ItemType == ItemTypeEnum.Shield));
        }

        Assert.Equal(new[] { 0, 1 }, shieldCounts.OrderBy(count => count));
    }

    [Fact]
    public void PickEquipment_StillGivesAMeleeWeapon_WhenTheSiblingHasNoMeleeSkill()
    {
        var polearm = CreateItem(ItemTypeEnum.Polearm, 50);
        var player = CreateEquipment((EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 100)));

        var picks = Pick(player, new List<ItemObject> { polearm }, weaponSkill: _ => 0);

        Assert.Same(polearm, picks[(int)EquipmentIndex.Weapon0].Item);
    }

    [Theory]
    // The player's sword can be copied.
    [InlineData(false)]
    // A sister can't use the player's sword, so she gets the cheapest melee weapon.
    [InlineData(true)]
    public void PickEquipment_GivesThePlayersOrTheCheapestMeleeWeapon_WhenNoneIsCheaper(bool isFemale)
    {
        var playerSword = CreateItem(ItemTypeEnum.OneHandedWeapon, 10);
        playerSword.ItemFlags = isFemale ? ItemFlags.NotUsableByFemale : 0;
        var cheapestMelee = CreateItem(ItemTypeEnum.Polearm, 20);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, playerSword),
            // The player's cheapest weapon, but not one to fight with up close.
            (EquipmentIndex.Weapon1, CreateItem(ItemTypeEnum.Thrown, 1)));
        var items = new List<ItemObject> { cheapestMelee, CreateItem(ItemTypeEnum.OneHandedWeapon, 30) };

        for (int i = 0; i < 20; i++)
        {
            var picks = SiblingEquipmentPicker.PickEquipment(player, items, culture, isFemale, canRide: true, AnyWeaponSkill);

            var weapons = WeaponSlots.Select(slot => picks[(int)slot].Item).Where(item => item != null);
            Assert.Equal(new[] { isFemale ? cheapestMelee : playerSword }, weapons);
        }
    }

    [Fact]
    public void PickEquipment_ComparesAgainstThePlayersModifiedValue()
    {
        var player = new Equipment();
        var shoddy = new ItemModifier { PriceMultiplier = 0.5f };
        player[EquipmentIndex.Head] = new EquipmentElement(CreateItem(ItemTypeEnum.HeadArmor, 100), shoddy);
        player[EquipmentIndex.Gloves] = new EquipmentElement(CreateItem(ItemTypeEnum.HandArmor, 100), shoddy);
        var belowModifiedValue = CreateItem(ItemTypeEnum.HandArmor, 40);
        // Below the helmet's base value of 100, but not its modified value of 50.
        var items = new List<ItemObject> { CreateItem(ItemTypeEnum.HeadArmor, 60), belowModifiedValue };

        var picks = Pick(player, items);

        Assert.True(picks[(int)EquipmentIndex.Head].IsEmpty);
        Assert.Same(belowModifiedValue, picks[(int)EquipmentIndex.Gloves].Item);
    }

    [Theory]
    // A cheaper horse, with a cheaper harness for it.
    [InlineData(800, HorseFamily, true)]
    // A cheaper camel, which the only cheaper harness doesn't suit.
    [InlineData(800, CamelFamily, false)]
    // No cheaper mount, so no harness either.
    [InlineData(1200, HorseFamily, false)]
    public void PickEquipment_GivesAHarnessOnlyForAMountItSuits(int mountValue, int mountFamily, bool getsHarness)
    {
        var player = CreateEquipment(
            (EquipmentIndex.Horse, CreateMount(1000, HorseFamily)),
            (EquipmentIndex.HorseHarness, CreateHarness(500, HorseFamily)));
        var harness = CreateHarness(300, HorseFamily);
        var items = new List<ItemObject> { CreateMount(mountValue, mountFamily), harness };

        var picks = Pick(player, items);

        Assert.Equal(getsHarness ? harness : null, picks[(int)EquipmentIndex.HorseHarness].Item);
    }

    [Fact]
    public void PickEquipment_GivesNoMount_WhenTheSiblingCantRide()
    {
        var player = CreateEquipment(
            (EquipmentIndex.Horse, CreateMount(1000, HorseFamily)),
            (EquipmentIndex.HorseHarness, CreateHarness(500, HorseFamily)));
        var items = new List<ItemObject> { CreateMount(800, HorseFamily), CreateHarness(300, HorseFamily) };

        var picks = Pick(player, items, canRide: false);

        Assert.True(picks[(int)EquipmentIndex.Horse].IsEmpty);
        Assert.True(picks[(int)EquipmentIndex.HorseHarness].IsEmpty);
    }

    [Fact]
    public void WomensItems_AreCivilianItemsWomenWearFarMoreOftenThanMen()
    {
        var ladysShoe = CreateCivilianItem(ItemTypeEnum.LegArmor, 1);
        var boots = CreateCivilianItem(ItemTypeEnum.LegArmor, 2);
        var dress = CreateCivilianItem(ItemTypeEnum.BodyArmor, 3);
        // Worn only by women, but battle gear.
        var ladysArmour = CreateItem(ItemTypeEnum.BodyArmor, 4);
        var characters = new List<(bool IsFemale, IEnumerable<ItemObject> Items)>();
        // One woman in two wears the shoe, against one man in eight: four times as often.
        characters.AddRange(Characters(isFemale: true, 1, ladysShoe, boots));
        characters.AddRange(Characters(isFemale: true, 1, boots, dress, ladysArmour));
        characters.AddRange(Characters(isFemale: false, 1, ladysShoe));
        // Every woman wears the boots, against seven men in eight: not three times as often.
        characters.AddRange(Characters(isFemale: false, 7, boots));

        var womensItems = SiblingEquipmentPicker.WomensItems(characters);

        Assert.Equal(new[] { ladysShoe, dress }, womensItems.OrderBy(item => item.Value));
    }

    private static IEnumerable<(bool IsFemale, IEnumerable<ItemObject> Items)> Characters(bool isFemale, int count,
        params ItemObject[] items) =>
        Enumerable.Repeat((isFemale, (IEnumerable<ItemObject>)items), count);

    private static Equipment CreateEquipment(params (EquipmentIndex Slot, ItemObject Item)[] slots)
    {
        var equipment = new Equipment();
        foreach (var (slot, item) in slots)
            equipment[slot] = new EquipmentElement(item);
        return equipment;
    }

    private EquipmentElement[] Pick(Equipment player, List<ItemObject> items, bool canRide = true,
        Func<ItemObject, int>? weaponSkill = null) =>
        SiblingEquipmentPicker.PickEquipment(player, items, culture, isFemale: false, canRide, weaponSkill ?? AnyWeaponSkill);

    private static int AnyWeaponSkill(ItemObject item) => 1;

    private ItemObject CreateItem(ItemTypeEnum type, int value) =>
        new ItemObject($"{type}_{value}") { Type = type, Value = value, Culture = culture };

    private ItemObject CreateCivilianItem(ItemTypeEnum type, int value)
    {
        var item = CreateItem(type, value);
        item.ItemFlags = ItemFlags.Civilian;
        return item;
    }

    private ItemObject CreateMount(int value, int family)
    {
        var mount = CreateItem(ItemTypeEnum.Horse, value);
        mount.ItemComponent = new HorseComponent { Monster = new Monster { FamilyType = family } };
        return mount;
    }

    private ItemObject CreateHarness(int value, int family)
    {
        var harness = CreateItem(ItemTypeEnum.HorseHarness, value);
        harness.ItemComponent = new ArmorComponent(harness) { FamilyType = family };
        return harness;
    }
}
