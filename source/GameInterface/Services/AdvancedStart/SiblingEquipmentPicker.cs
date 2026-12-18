using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Core;
using TaleWorlds.Library;
using static TaleWorlds.Core.ItemObject;

namespace GameInterface.Services.AdvancedStart;

/// <summary>
/// Gives a joining player's sibling equipment below the player's own start, since a lord template's equipment is far
/// stronger than most starts.
/// </summary>
public interface ISiblingEquipmentPicker : IGameAbstraction
{
    /// <summary>Server: replaces the sibling's battle and civilian equipment with merchandise of their
    /// culture or of no culture, each item worth less than the player's item of the same type in that slot. A slot with nothing cheaper
    /// is left empty, except that the body and leg slots and one weapon slot get the cheapest there is.</summary>
    void Outfit(Hero sibling, Hero player);
}

/// <inheritdoc cref="ISiblingEquipmentPicker"/>
internal class SiblingEquipmentPicker : ISiblingEquipmentPicker
{
    // Generic gear such as plain shoes, capes and arrows, which the item data leaves without a culture or gives this one.
    internal const string NeutralCultureId = "neutral_culture";

    private static readonly EquipmentIndex[] AlwaysFilledSlots = { EquipmentIndex.Body, EquipmentIndex.Leg };

    private static readonly EquipmentIndex[] PrimaryWeaponSlots =
    {
        EquipmentIndex.Weapon0, EquipmentIndex.Weapon1, EquipmentIndex.Weapon2, EquipmentIndex.Weapon3,
    };

    private static readonly ItemTypeEnum[] MeleeWeaponTypes =
    {
        ItemTypeEnum.OneHandedWeapon, ItemTypeEnum.TwoHandedWeapon, ItemTypeEnum.Polearm,
    };

    private static readonly ItemTypeEnum[] WeaponTypes = MeleeWeaponTypes.Concat(new[]
    {
        ItemTypeEnum.Bow, ItemTypeEnum.Crossbow, ItemTypeEnum.Sling, ItemTypeEnum.Thrown, ItemTypeEnum.Pistol,
        ItemTypeEnum.Musket,
    }).ToArray();

    public void Outfit(Hero sibling, Hero player)
    {
        EquipmentElement[] Pick(Equipment playerEquipment) =>
            PickEquipment(playerEquipment, Items.All, sibling.Culture, sibling.IsFemale);

        Replace(sibling.BattleEquipment, Pick(player.BattleEquipment));
        Replace(sibling.CivilianEquipment, Pick(player.CivilianEquipment));
    }

    private static void Replace(Equipment equipment, EquipmentElement[] picks)
    {
        for (int i = 0; i < picks.Length; i++)
            equipment[i] = picks[i];
    }

    internal static EquipmentElement[] PickEquipment(Equipment playerEquipment, IEnumerable<ItemObject> allItems,
        BasicCultureObject culture, bool isFemale)
    {
        var items = EligibleItems(allItems, culture, isFemale, playerEquipment.IsCivilian);
        var picks = PickCheaperItems(playerEquipment, items);
        FillAlwaysFilledSlots(picks, items);
        EnsureAWeapon(picks, items);
        return picks;
    }

    private static List<ItemObject> EligibleItems(IEnumerable<ItemObject> allItems, BasicCultureObject culture,
        bool isFemale, bool civilianOnly)
    {
        var unusable = isFemale ? ItemFlags.NotUsableByFemale : ItemFlags.NotUsableByMale;
        return allItems
            .Where(item => item.Culture == null || item.Culture == culture || item.Culture.StringId == NeutralCultureId)
            .Where(item => !item.NotMerchandise)
            .Where(item => !item.ItemFlags.HasAnyFlag(unusable))
            .Where(item => item.IsCivilian || !civilianOnly)
            .ToList();
    }

    private static EquipmentElement[] PickCheaperItems(Equipment playerEquipment, List<ItemObject> items)
    {
        var picks = new EquipmentElement[Equipment.EquipmentSlotLength];
        for (int i = 0; i < picks.Length; i++)
        {
            var slot = (EquipmentIndex)i;
            var playerElement = playerEquipment[slot];
            if (playerElement.IsEmpty) continue;

            var cheaper = items.Where(item => item.ItemType == playerElement.Item.ItemType &&
                                              item.Value < playerElement.ItemValue &&
                                              Equipment.IsItemFitsToSlot(slot, item) &&
                                              FitsMount(slot, item, picks))
                .ToList();
            picks[i] = new EquipmentElement(cheaper.GetRandomElement());
        }

        return picks;
    }

    // The slot loop has already picked the horse, since Horse comes before HorseHarness.
    private static bool FitsMount(EquipmentIndex slot, ItemObject item, EquipmentElement[] picks)
    {
        if (slot != EquipmentIndex.HorseHarness) return true;

        var horse = picks[(int)EquipmentIndex.Horse];
        return !horse.IsEmpty && item.ArmorComponent.FamilyType == horse.Item.HorseComponent.Monster.FamilyType;
    }

    private static void FillAlwaysFilledSlots(EquipmentElement[] picks, List<ItemObject> items)
    {
        foreach (var slot in AlwaysFilledSlots)
        {
            if (picks[(int)slot].IsEmpty)
                picks[(int)slot] = Cheapest(items, item => Equipment.IsItemFitsToSlot(slot, item));
        }
    }

    private static void EnsureAWeapon(EquipmentElement[] picks, List<ItemObject> items)
    {
        var weaponSlotItems = PrimaryWeaponSlots.Select(slot => picks[(int)slot].Item);
        if (weaponSlotItems.Any(item => item != null && WeaponTypes.Contains(item.ItemType))) return;

        var weaponSlot = PrimaryWeaponSlots
            .Where(slot => picks[(int)slot].IsEmpty)
            .DefaultIfEmpty(EquipmentIndex.Weapon0)
            .First();
        picks[(int)weaponSlot] = Cheapest(items, item => MeleeWeaponTypes.Contains(item.ItemType) &&
                                                         Equipment.IsItemFitsToSlot(weaponSlot, item));
    }

    private static EquipmentElement Cheapest(List<ItemObject> items, Func<ItemObject, bool> fits) =>
        new EquipmentElement(items.Where(fits).OrderBy(item => item.Value).FirstOrDefault());
}
