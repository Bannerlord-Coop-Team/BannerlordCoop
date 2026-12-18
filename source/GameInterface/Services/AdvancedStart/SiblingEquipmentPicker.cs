using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Extensions;
using TaleWorlds.Core;
using TaleWorlds.Library;
using static TaleWorlds.Core.ItemObject;

namespace GameInterface.Services.AdvancedStart;

/// <summary>Swaps a sibling's lord template gear, which outclasses most starts, for gear below the player's.</summary>
public interface ISiblingEquipmentPicker : IGameAbstraction
{
    /// <summary>Server: townsfolk clothes, and battle gear of the sibling's culture cheaper than the player's.
    /// Set the sibling's skills first, since they decide the weapons and horse.</summary>
    void Outfit(Hero sibling, Hero player, CharacterObject townsfolk);
}

/// <inheritdoc cref="ISiblingEquipmentPicker"/>
internal class SiblingEquipmentPicker : ISiblingEquipmentPicker
{
    // Generic gear such as plain shoes and arrows has no culture or this one.
    internal const string NeutralCultureId = "neutral_culture";

    private static readonly EquipmentIndex[] PrimaryWeaponSlots =
    {
        EquipmentIndex.Weapon0, EquipmentIndex.Weapon1, EquipmentIndex.Weapon2, EquipmentIndex.Weapon3,
    };

    private static readonly ItemTypeEnum[] MeleeWeaponTypes =
    {
        ItemTypeEnum.OneHandedWeapon, ItemTypeEnum.TwoHandedWeapon, ItemTypeEnum.Polearm,
    };

    // The weapons vanilla gives an ammo type. Muskets have none, so they're left out.
    private static readonly ItemTypeEnum[] RangedWeaponTypes =
    {
        ItemTypeEnum.Bow, ItemTypeEnum.Crossbow, ItemTypeEnum.Sling, ItemTypeEnum.Pistol,
    };

    private static readonly ItemTypeEnum[] WeaponTypes = MeleeWeaponTypes
        .Concat(new[] { ItemTypeEnum.Shield, ItemTypeEnum.Thrown })
        .Concat(RangedWeaponTypes)
        .ToArray();

    // Civilian items of these types look out of place with armour. Civilian boots, gloves and weapons are ordinary gear.
    private static readonly ItemTypeEnum[] ClothingTypes =
    {
        ItemTypeEnum.HeadArmor, ItemTypeEnum.BodyArmor, ItemTypeEnum.Cape,
    };

    private readonly IWomensItemFinder womensItemFinder;

    public SiblingEquipmentPicker(IWomensItemFinder womensItemFinder)
    {
        this.womensItemFinder = womensItemFinder;
    }

    public void Outfit(Hero sibling, Hero player, CharacterObject townsfolk)
    {
        bool CanUse(ItemObject item) =>
            CharacterHelper.CanUseItem(sibling.CharacterObject, new EquipmentElement(item)) &&
            (!item.HasHorseComponent || sibling.GetSkillValue(DefaultSkills.Riding) > 0);
        int WeaponSkill(ItemObject item) => item.RelevantSkill == null ? 0 : sibling.GetSkillValue(item.RelevantSkill);

        IEnumerable<ItemObject> items = sibling.IsFemale ? Items.All : Items.All.Except(womensItemFinder.FindAll());
        var battlePicks = PickEquipment(player.BattleEquipment, items, sibling.Culture, CanUse, WeaponSkill);
        for (int slot = 0; slot < battlePicks.Length; slot++)
            sibling.BattleEquipment[slot] = battlePicks[slot];

        sibling.CivilianEquipment.FillFrom(townsfolk.RandomCivilianEquipment, useSourceEquipmentType: false);
    }

    internal static EquipmentElement[] PickEquipment(Equipment playerEquipment, IEnumerable<ItemObject> allItems,
        BasicCultureObject culture, Func<ItemObject, bool> canUse, Func<ItemObject, int> weaponSkill)
    {
        var items = EligibleItems(allItems, culture, canUse);
        var picks = PickCheaperItems(playerEquipment, items);
        var body = (int)EquipmentIndex.Body;
        if (picks[body].IsEmpty) picks[body] = PickFallbackBody(playerEquipment, items, canUse);
        PickWeapons(picks, playerEquipment, items, canUse, weaponSkill);
        return picks;
    }

    private static List<ItemObject> EligibleItems(IEnumerable<ItemObject> allItems, BasicCultureObject culture,
        Func<ItemObject, bool> canUse)
    {
        return allItems
            .Where(item => item.Culture == null || item.Culture == culture || item.Culture.StringId == NeutralCultureId)
            .Where(item => !item.NotMerchandise)
            .Where(canUse)
            .ToList();
    }

    private static EquipmentElement[] PickCheaperItems(Equipment playerEquipment, List<ItemObject> items)
    {
        var picks = new EquipmentElement[Equipment.EquipmentSlotLength];
        for (int i = 0; i < picks.Length; i++)
        {
            var slot = (EquipmentIndex)i;
            var playerElement = playerEquipment[slot];
            if (playerElement.IsEmpty || PrimaryWeaponSlots.Contains(slot)) continue;

            var cheaper = CheaperOfType(items, playerElement.Item.ItemType, slot, playerEquipment)
                .Where(item => MatchesPlayersClothing(item, playerElement) && FitsMount(slot, item, picks))
                .ToList();
            picks[i] = new EquipmentElement(cheaper.GetRandomElement());
        }

        return picks;
    }

    private static bool MatchesPlayersClothing(ItemObject item, EquipmentElement playerElement)
    {
        bool isTownClothing = item.IsCivilian && ClothingTypes.Contains(item.ItemType);
        if (!isTownClothing) return true;

        return playerElement.IsEmpty || playerElement.Item.IsCivilian;
    }

    // The slot loop has already picked the horse, since Horse comes before HorseHarness.
    private static bool FitsMount(EquipmentIndex slot, ItemObject item, EquipmentElement[] picks)
    {
        if (slot != EquipmentIndex.HorseHarness) return true;

        var horse = picks[(int)EquipmentIndex.Horse];
        return !horse.IsEmpty && item.ArmorComponent.FamilyType == horse.Item.HorseComponent.Monster.FamilyType;
    }

    // Nobody goes without body armour, so it can cost as much as the player's or more.
    private static EquipmentElement PickFallbackBody(Equipment playerEquipment, List<ItemObject> items,
        Func<ItemObject, bool> canUse)
    {
        var playerBody = playerEquipment[EquipmentIndex.Body];
        if (!playerBody.IsEmpty && canUse(playerBody.Item)) return playerBody;

        return Cheapest(items, item => Equipment.IsItemFitsToSlot(EquipmentIndex.Body, item) && MatchesPlayersClothing(item, playerBody));
    }

    private static void PickWeapons(EquipmentElement[] picks, Equipment playerEquipment, List<ItemObject> items,
        Func<ItemObject, bool> canUse, Func<ItemObject, int> weaponSkill)
    {
        List<ItemObject> AmmoFor(ItemTypeEnum rangedType, EquipmentIndex ammoSlot) =>
            CheaperOfType(items, GetAmmoTypeForItemType(rangedType), ammoSlot, playerEquipment);

        var slots = ChooseWeaponSlots(playerEquipment);
        picks[(int)slots[0]] = PickMeleeWeapon(slots[0], playerEquipment, items, canUse, weaponSkill);

        for (int i = 1; i < slots.Count; i++)
        {
            var slot = slots[i];
            int next = i + 1;
            bool hasShield = picks.Any(pick => pick.Item?.ItemType == ItemTypeEnum.Shield);
            var types = WeaponTypes
                .Where(type => type != ItemTypeEnum.Shield || !hasShield)
                // A ranged weapon only when the next slot can take its ammo.
                .Where(type => !RangedWeaponTypes.Contains(type) || (next < slots.Count && AmmoFor(type, slots[next]).Count > 0));
            var weapon = PickBySkill(types, type => CheaperOfType(items, type, slot, playerEquipment), weaponSkill);
            if (weapon == null) continue;

            picks[(int)slot] = new EquipmentElement(weapon);
            if (!RangedWeaponTypes.Contains(weapon.ItemType)) continue;

            picks[(int)slots[next]] = new EquipmentElement(AmmoFor(weapon.ItemType, slots[next]).GetRandomElement());
            // The ammo took the next slot.
            i++;
        }
    }

    // A random number of the slots the player has filled, in order.
    private static List<EquipmentIndex> ChooseWeaponSlots(Equipment playerEquipment)
    {
        var playerSlots = PrimaryWeaponSlots
            .Where(slot => !playerEquipment[slot].IsEmpty)
            .DefaultIfEmpty(EquipmentIndex.Weapon0)
            .ToList();
        return playerSlots
            .OrderBy(_ => MBRandom.RandomFloat)
            .Take(MBRandom.RandomInt(1, playerSlots.Count + 1))
            .OrderBy(slot => slot)
            .ToList();
    }

    // Nobody goes without a melee weapon, so it can cost as much as the player's or more.
    private static EquipmentElement PickMeleeWeapon(EquipmentIndex slot, Equipment playerEquipment, List<ItemObject> items,
        Func<ItemObject, bool> canUse, Func<ItemObject, int> weaponSkill)
    {
        List<ItemObject> CandidatesOf(ItemTypeEnum type) => CheaperOfType(items, type, slot, playerEquipment);

        // With no melee skill at all, every melee type is as likely.
        var cheaper = PickBySkill(MeleeWeaponTypes, CandidatesOf, weaponSkill) ??
                      PickBySkill(MeleeWeaponTypes, CandidatesOf, _ => 1);
        if (cheaper != null) return new EquipmentElement(cheaper);

        var playersMelee = PrimaryWeaponSlots
            .Select(playerSlot => playerEquipment[playerSlot])
            .Where(element => !element.IsEmpty && canUse(element.Item) && MeleeWeaponTypes.Contains(element.Item.ItemType))
            .OrderBy(element => element.ItemValue)
            .ToList();
        if (playersMelee.Count > 0) return playersMelee[0];

        return Cheapest(items, item => MeleeWeaponTypes.Contains(item.ItemType) && Equipment.IsItemFitsToSlot(slot, item));
    }

    // A type's odds follow the sibling's skill for its items, and a type they have no skill for is never picked.
    private static ItemObject PickBySkill(IEnumerable<ItemTypeEnum> types, Func<ItemTypeEnum, List<ItemObject>> candidatesOf,
        Func<ItemObject, int> weaponSkill)
    {
        var weightedTypes = types
            .Select(type => candidatesOf(type).Where(item => weaponSkill(item) > 0).ToList())
            .Where(candidates => candidates.Count > 0)
            .Select(candidates => (candidates, (float)candidates.Max(weaponSkill)))
            .ToList();
        return weightedTypes.Count == 0 ? null : MBRandom.ChooseWeighted(weightedTypes).GetRandomElement();
    }

    private static List<ItemObject> CheaperOfType(List<ItemObject> items, ItemTypeEnum type, EquipmentIndex slot,
        Equipment playerEquipment)
    {
        return items
            .Where(item => item.ItemType == type &&
                           item.Value < playerEquipment[slot].ItemValue &&
                           Equipment.IsItemFitsToSlot(slot, item))
            .ToList();
    }

    private static EquipmentElement Cheapest(List<ItemObject> items, Func<ItemObject, bool> fits) =>
        new EquipmentElement(items.Where(fits).OrderBy(item => item.Value).FirstOrDefault());
}
