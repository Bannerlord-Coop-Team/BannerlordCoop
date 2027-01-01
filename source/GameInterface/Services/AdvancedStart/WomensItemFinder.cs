using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace GameInterface.Services.AdvancedStart;

/// <summary>Works out which items are women's clothing. The game flags few items, so it goes by who wears them.</summary>
public interface IWomensItemFinder : IGameAbstraction
{
    /// <summary>The civilian items that women other than heroes wear far more often than men do.</summary>
    HashSet<ItemObject> FindAll();
}

/// <inheritdoc cref="IWomensItemFinder"/>
internal class WomensItemFinder : IWomensItemFinder
{
    // How many times more often women wear an item than men before it counts as women's.
    private const double WomensItemRatio = 3;

    // Heroes are left out, so siblings already given an item can't make it look unisex.
    public HashSet<ItemObject> FindAll() =>
        FindAmong(CharacterObject.All
            .Where(character => !character.IsHero)
            .Select(character => (character.IsFemale, character.AllEquipments
                .SelectMany(equipment => Enumerable.Range(0, Equipment.EquipmentSlotLength).Select(slot => equipment[slot].Item))
                .Where(item => item != null))));

    internal static HashSet<ItemObject> FindAmong(IEnumerable<(bool IsFemale, IEnumerable<ItemObject> Items)> characters)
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

        var womensItems = new HashSet<ItemObject>();
        foreach (var pair in wornByWomen)
        {
            // Only civilian ones, as the data's women skew noble.
            if (!pair.Key.IsCivilian) continue;

            double womenShare = (double)pair.Value / women;
            double menShare = wornByMen.TryGetValue(pair.Key, out var byMen) ? (double)byMen / men : 0;
            if (womenShare >= WomensItemRatio * menShare) womensItems.Add(pair.Key);
        }

        return womensItems;
    }
}
