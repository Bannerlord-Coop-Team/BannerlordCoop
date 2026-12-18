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
    /// <summary>Server: townsfolk clothes, and battle gear of the sibling's culture cheaper than the player's.</summary>
    void Outfit(Hero sibling, Hero player);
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

    // How many times more often women wear an item than men before it counts as women's.
    private const double WomensItemRatio = 3;

    public void Outfit(Hero sibling, Hero player)
    {
        IEnumerable<ItemObject> items = sibling.IsFemale ? Items.All : Items.All.Except(WomensItems(WornItems()));
        bool canRide = sibling.GetSkillValue(DefaultSkills.Riding) > 0;
        int WeaponSkill(ItemObject item) => item.RelevantSkill == null ? 0 : sibling.GetSkillValue(item.RelevantSkill);
        var battlePicks = PickEquipment(player.BattleEquipment, items, sibling.Culture, sibling.IsFemale, canRide, WeaponSkill);
        Replace(sibling.BattleEquipment, slot => battlePicks[slot]);

        var townsfolk = sibling.IsFemale ? sibling.Culture.Townswoman : sibling.Culture.Townsman;
        var outfit = townsfolk.RandomCivilianEquipment;
        Replace(sibling.CivilianEquipment, slot => outfit[slot]);
    }

    private static void Replace(Equipment equipment, Func<int, EquipmentElement> pickFor)
    {
        for (int slot = 0; slot < Equipment.EquipmentSlotLength; slot++)
            equipment[slot] = pickFor(slot);
    }

    // Heroes are left out, so siblings already given an item can't make it look unisex.
    private static IEnumerable<(bool IsFemale, IEnumerable<ItemObject> Items)> WornItems() =>
        CharacterObject.All
            .Where(character => !character.IsHero)
            .Select(character => (character.IsFemale, character.AllEquipments
                .SelectMany(equipment => Enumerable.Range(0, Equipment.EquipmentSlotLength).Select(slot => equipment[slot].Item))
                .Where(item => item != null)));

    // Few items are flagged NotUsableByMale, so it goes by who wears them. Only civilian ones, as the data's women skew noble.
    internal static HashSet<ItemObject> WomensItems(IEnumerable<(bool IsFemale, IEnumerable<ItemObject> Items)> characters)
    {
        int women = 0, men = 0;
        var wornByWomen = new Dictionary<ItemObject, int>();
        var wornByMen = new Dictionary<ItemObject, int>();
        foreach (var (isFemale, items) in characters)
        {
            if (isFemale) women++;
            else men++;

            var wornBy = isFemale ? wornByWomen : wornByMen;
            foreach (var item in items.Distinct())
                wornBy[item] = wornBy.TryGetValue(item, out var count) ? count + 1 : 1;
        }

        return new HashSet<ItemObject>(wornByWomen
            .Where(pair => pair.Key.IsCivilian)
            .Where(pair =>
            {
                double womenShare = (double)pair.Value / women;
                double menShare = wornByMen.TryGetValue(pair.Key, out var byMen) ? (double)byMen / men : 0;
                return womenShare >= WomensItemRatio * menShare;
            })
            .Select(pair => pair.Key));
    }

    internal static EquipmentElement[] PickEquipment(Equipment playerEquipment, IEnumerable<ItemObject> allItems,
        BasicCultureObject culture, bool isFemale, bool canRide, Func<ItemObject, int> weaponSkill)
    {
        var unusable = isFemale ? ItemFlags.NotUsableByFemale : ItemFlags.NotUsableByMale;
        var items = EligibleItems(allItems, culture, unusable);
        var picks = PickCheaperItems(playerEquipment, items, canRide);
        FillBody(picks, playerEquipment, items, unusable);
        PickWeapons(picks, playerEquipment, items, unusable, weaponSkill);
        return picks;
    }

    private static List<ItemObject> EligibleItems(IEnumerable<ItemObject> allItems, BasicCultureObject culture, ItemFlags unusable)
    {
        return allItems
            .Where(item => item.Culture == null || item.Culture == culture || item.Culture.StringId == NeutralCultureId)
            .Where(item => !item.NotMerchandise)
            .Where(item => !item.ItemFlags.HasAnyFlag(unusable))
            .ToList();
    }

    private static EquipmentElement[] PickCheaperItems(Equipment playerEquipment, List<ItemObject> items, bool canRide)
    {
        var picks = new EquipmentElement[Equipment.EquipmentSlotLength];
        for (int i = 0; i < picks.Length; i++)
        {
            var slot = (EquipmentIndex)i;
            var playerElement = playerEquipment[slot];
            if (playerElement.IsEmpty || PrimaryWeaponSlots.Contains(slot)) continue;
            if (slot == EquipmentIndex.Horse && !canRide) continue;

            var cheaper = CheaperOfType(items, playerElement.Item.ItemType, slot, playerEquipment)
                .Where(item => MatchesPlayersClothing(item, playerElement) && FitsMount(slot, item, picks))
                .ToList();
            picks[i] = new EquipmentElement(cheaper.GetRandomElement());
        }

        return picks;
    }

    private static bool MatchesPlayersClothing(ItemObject item, EquipmentElement playerElement) =>
        !item.IsCivilian || !ClothingTypes.Contains(item.ItemType) || playerElement.IsEmpty || playerElement.Item.IsCivilian;

    // The slot loop has already picked the horse, since Horse comes before HorseHarness.
    private static bool FitsMount(EquipmentIndex slot, ItemObject item, EquipmentElement[] picks)
    {
        if (slot != EquipmentIndex.HorseHarness) return true;

        var horse = picks[(int)EquipmentIndex.Horse];
        return !horse.IsEmpty && item.ArmorComponent.FamilyType == horse.Item.HorseComponent.Monster.FamilyType;
    }

    private static void FillBody(EquipmentElement[] picks, Equipment playerEquipment, List<ItemObject> items, ItemFlags unusable)
    {
        var body = EquipmentIndex.Body;
        if (!picks[(int)body].IsEmpty) return;

        var playerBody = playerEquipment[body];
        picks[(int)body] = CanUse(playerBody, unusable)
            ? playerBody
            : Cheapest(items, item => Equipment.IsItemFitsToSlot(body, item) && MatchesPlayersClothing(item, playerBody));
    }

    private static void PickWeapons(EquipmentElement[] picks, Equipment playerEquipment, List<ItemObject> items,
        ItemFlags unusable, Func<ItemObject, int> weaponSkill)
    {
        var playerSlots = PrimaryWeaponSlots
            .Where(slot => !playerEquipment[slot].IsEmpty)
            .DefaultIfEmpty(EquipmentIndex.Weapon0)
            .ToList();
        var slots = new Queue<EquipmentIndex>(playerSlots
            .OrderBy(_ => MBRandom.RandomFloat)
            .Take(MBRandom.RandomInt(1, playerSlots.Count + 1))
            .OrderBy(slot => slot));

        var meleeSlot = slots.Dequeue();
        picks[(int)meleeSlot] = PickMeleeWeapon(meleeSlot, playerEquipment, items, unusable, weaponSkill);

        while (slots.Count > 0)
        {
            var slot = slots.Dequeue();
            List<ItemObject> AmmoFor(ItemTypeEnum type) =>
                CheaperOfType(items, GetAmmoTypeForItemType(type), slots.Peek(), playerEquipment);

            bool hasShield = picks.Any(pick => pick.Item?.ItemType == ItemTypeEnum.Shield);
            var types = WeaponTypes
                .Where(type => type != ItemTypeEnum.Shield || !hasShield)
                // A ranged weapon only when the next slot can take its ammo.
                .Where(type => !RangedWeaponTypes.Contains(type) || (slots.Count > 0 && AmmoFor(type).Count > 0));
            var weapon = PickBySkill(types, type => CheaperOfType(items, type, slot, playerEquipment), weaponSkill);
            if (weapon == null) continue;

            picks[(int)slot] = new EquipmentElement(weapon);
            if (!RangedWeaponTypes.Contains(weapon.ItemType)) continue;

            picks[(int)slots.Peek()] = new EquipmentElement(AmmoFor(weapon.ItemType).GetRandomElement());
            slots.Dequeue();
        }
    }

    private static EquipmentElement PickMeleeWeapon(EquipmentIndex slot, Equipment playerEquipment, List<ItemObject> items,
        ItemFlags unusable, Func<ItemObject, int> weaponSkill)
    {
        List<ItemObject> CandidatesOf(ItemTypeEnum type) => CheaperOfType(items, type, slot, playerEquipment);

        // With no melee skill at all, every melee type is as likely.
        var cheaper = PickBySkill(MeleeWeaponTypes, CandidatesOf, weaponSkill) ??
                      PickBySkill(MeleeWeaponTypes, CandidatesOf, _ => 1);
        if (cheaper != null) return new EquipmentElement(cheaper);

        var playersMelee = PrimaryWeaponSlots
            .Select(playerSlot => playerEquipment[playerSlot])
            .Where(element => CanUse(element, unusable) && MeleeWeaponTypes.Contains(element.Item.ItemType))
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

    private static bool CanUse(EquipmentElement playerElement, ItemFlags unusable) =>
        !playerElement.IsEmpty && !playerElement.Item.ItemFlags.HasAnyFlag(unusable);

    private static EquipmentElement Cheapest(List<ItemObject> items, Func<ItemObject, bool> fits) =>
        new EquipmentElement(items.Where(fits).OrderBy(item => item.Value).FirstOrDefault());
}
