using GameInterface.Services.AdvancedStart;
using System.Collections.Generic;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.ItemObject;

namespace GameInterface.Tests.Services.AdvancedStart;

public class SiblingEquipmentPickerTests
{
    private const int HorseFamily = 1;
    private const int CamelFamily = 2;

    // Leaves nothing cheaper, so the body slot takes the cheapest eligible item instead of a random one.
    private const int CheaperThanEveryItem = 50;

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
        var player = CreateEquipment((EquipmentIndex.Body, CreateItem(ItemTypeEnum.BodyArmor, CheaperThanEveryItem)));

        var picks = SiblingEquipmentPicker.PickEquipment(player,
            new List<ItemObject> { otherCulture, notMerchandise, menOnly, wearable }, culture, isFemale: true);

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

    [Fact]
    public void PickEquipment_PicksOnlyCivilianItemsForCivilianEquipment()
    {
        var civilianBody = CreateItem(ItemTypeEnum.BodyArmor, 300);
        civilianBody.ItemFlags = ItemFlags.Civilian;
        var player = new Equipment(Equipment.EquipmentType.Civilian);
        player[EquipmentIndex.Body] = new EquipmentElement(CreateItem(ItemTypeEnum.BodyArmor, CheaperThanEveryItem));

        var picks = Pick(player, new List<ItemObject> { CreateItem(ItemTypeEnum.BodyArmor, 100), civilianBody });

        Assert.Same(civilianBody, picks[(int)EquipmentIndex.Body].Item);
    }

    [Fact]
    public void PickEquipment_GivesEachSlotACheaperItemOfThePlayersType()
    {
        var cheaperSword = CreateItem(ItemTypeEnum.OneHandedWeapon, 50);
        var cheaperBody = CreateItem(ItemTypeEnum.BodyArmor, 400);
        var cheaperBoots = CreateItem(ItemTypeEnum.LegArmor, 20);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 100)),
            (EquipmentIndex.Body, CreateItem(ItemTypeEnum.BodyArmor, 500)),
            (EquipmentIndex.Leg, CreateItem(ItemTypeEnum.LegArmor, 30)));
        var items = new List<ItemObject>
        {
            cheaperSword, CreateItem(ItemTypeEnum.OneHandedWeapon, 150),
            CreateItem(ItemTypeEnum.Polearm, 10),
            cheaperBody, CreateItem(ItemTypeEnum.BodyArmor, 600),
            cheaperBoots,
        };

        var picks = Pick(player, items);

        Assert.Same(cheaperSword, picks[(int)EquipmentIndex.Weapon0].Item);
        Assert.Same(cheaperBody, picks[(int)EquipmentIndex.Body].Item);
        Assert.Same(cheaperBoots, picks[(int)EquipmentIndex.Leg].Item);
    }

    [Fact]
    public void PickEquipment_LeavesASlotWithNothingCheaperEmpty_ExceptBodyLegsAndOneWeapon()
    {
        var cheapestBody = CreateItem(ItemTypeEnum.BodyArmor, 200);
        var cheapestBoots = CreateItem(ItemTypeEnum.LegArmor, 60);
        var cheapestMelee = CreateItem(ItemTypeEnum.OneHandedWeapon, 20);
        var cheaperShield = CreateItem(ItemTypeEnum.Shield, 5);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 10)),
            (EquipmentIndex.Weapon1, CreateItem(ItemTypeEnum.Bow, 10)),
            (EquipmentIndex.Weapon2, CreateItem(ItemTypeEnum.Shield, 100)),
            (EquipmentIndex.Weapon3, CreateItem(ItemTypeEnum.Thrown, 1)),
            (EquipmentIndex.Head, CreateItem(ItemTypeEnum.HeadArmor, 100)),
            (EquipmentIndex.Body, CreateItem(ItemTypeEnum.BodyArmor, 100)));
        var items = new List<ItemObject>
        {
            CreateItem(ItemTypeEnum.BodyArmor, 300), cheapestBody,
            CreateItem(ItemTypeEnum.LegArmor, 80), cheapestBoots,
            CreateItem(ItemTypeEnum.OneHandedWeapon, 30), cheapestMelee,
            CreateItem(ItemTypeEnum.Polearm, 25), CreateItem(ItemTypeEnum.Bow, 50),
            // The cheapest weapon, but not one to fight with up close.
            CreateItem(ItemTypeEnum.Thrown, 2),
            cheaperShield,
            // Worth the same as the player's helmet, which isn't less.
            CreateItem(ItemTypeEnum.HeadArmor, 100), CreateItem(ItemTypeEnum.HandArmor, 1),
        };

        var picks = Pick(player, items);

        Assert.Same(cheapestMelee, picks[(int)EquipmentIndex.Weapon0].Item);
        Assert.True(picks[(int)EquipmentIndex.Weapon1].IsEmpty);
        Assert.Same(cheaperShield, picks[(int)EquipmentIndex.Weapon2].Item);
        Assert.True(picks[(int)EquipmentIndex.Weapon3].IsEmpty);
        Assert.True(picks[(int)EquipmentIndex.Head].IsEmpty);
        Assert.Same(cheapestBody, picks[(int)EquipmentIndex.Body].Item);
        Assert.Same(cheapestBoots, picks[(int)EquipmentIndex.Leg].Item);
        Assert.True(picks[(int)EquipmentIndex.Gloves].IsEmpty);
    }

    [Fact]
    public void PickEquipment_GivesNoExtraWeapon_WhenACheaperOneWasPicked()
    {
        var cheaperBow = CreateItem(ItemTypeEnum.Bow, 40);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.OneHandedWeapon, 10)),
            (EquipmentIndex.Weapon1, CreateItem(ItemTypeEnum.Bow, 50)));
        var items = new List<ItemObject> { CreateItem(ItemTypeEnum.OneHandedWeapon, 20), cheaperBow };

        var picks = Pick(player, items);

        Assert.True(picks[(int)EquipmentIndex.Weapon0].IsEmpty);
        Assert.Same(cheaperBow, picks[(int)EquipmentIndex.Weapon1].Item);
    }

    [Fact]
    public void PickEquipment_ReplacesWeapon0WithAMeleeWeapon_WhenEveryWeaponSlotHoldsAShieldOrAmmo()
    {
        var cheapestMelee = CreateItem(ItemTypeEnum.Polearm, 20);
        var cheaperShield = CreateItem(ItemTypeEnum.Shield, 50);
        var cheaperArrows = CreateItem(ItemTypeEnum.Arrows, 10);
        var player = CreateEquipment(
            (EquipmentIndex.Weapon0, CreateItem(ItemTypeEnum.Shield, 100)),
            (EquipmentIndex.Weapon1, CreateItem(ItemTypeEnum.Shield, 100)),
            (EquipmentIndex.Weapon2, CreateItem(ItemTypeEnum.Arrows, 30)),
            (EquipmentIndex.Weapon3, CreateItem(ItemTypeEnum.Arrows, 30)));
        var items = new List<ItemObject>
        {
            cheaperShield, cheaperArrows, cheapestMelee, CreateItem(ItemTypeEnum.OneHandedWeapon, 40),
        };

        var picks = Pick(player, items);

        Assert.Same(cheapestMelee, picks[(int)EquipmentIndex.Weapon0].Item);
        Assert.Same(cheaperShield, picks[(int)EquipmentIndex.Weapon1].Item);
        Assert.Same(cheaperArrows, picks[(int)EquipmentIndex.Weapon2].Item);
        Assert.Same(cheaperArrows, picks[(int)EquipmentIndex.Weapon3].Item);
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

    private static Equipment CreateEquipment(params (EquipmentIndex Slot, ItemObject Item)[] slots)
    {
        var equipment = new Equipment();
        foreach (var (slot, item) in slots)
            equipment[slot] = new EquipmentElement(item);
        return equipment;
    }

    private EquipmentElement[] Pick(Equipment player, List<ItemObject> items) =>
        SiblingEquipmentPicker.PickEquipment(player, items, culture, isFemale: false);

    private ItemObject CreateItem(ItemTypeEnum type, int value) =>
        new ItemObject($"{type}_{value}") { Type = type, Value = value, Culture = culture };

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
