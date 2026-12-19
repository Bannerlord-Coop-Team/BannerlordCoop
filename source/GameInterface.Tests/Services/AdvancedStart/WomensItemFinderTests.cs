using GameInterface.Services.AdvancedStart;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.Core;
using Xunit;
using static TaleWorlds.Core.ItemObject;

namespace GameInterface.Tests.Services.AdvancedStart;

public class WomensItemFinderTests
{
    [Fact]
    public void FindAmong_PicksCivilianItemsWomenWearFarMoreOftenThanMen()
    {
        var ladysShoe = new ItemObject("ladys_shoe") { Value = 1, ItemFlags = ItemFlags.Civilian };
        var boots = new ItemObject("boots") { Value = 2, ItemFlags = ItemFlags.Civilian };
        var dress = new ItemObject("dress") { Value = 3, ItemFlags = ItemFlags.Civilian };
        // Worn only by women, but battle gear.
        var ladysArmour = new ItemObject("ladys_armour") { Value = 4 };
        var characters = new List<(bool IsFemale, IEnumerable<ItemObject> Items)>();
        // One woman in two wears the shoe, against one man in eight: four times as often.
        characters.AddRange(Characters(isFemale: true, 1, ladysShoe, boots));
        characters.AddRange(Characters(isFemale: true, 1, boots, dress, ladysArmour));
        characters.AddRange(Characters(isFemale: false, 1, ladysShoe));
        // Every woman wears the boots, against seven men in eight: not three times as often.
        characters.AddRange(Characters(isFemale: false, 7, boots));

        var womensItems = WomensItemFinder.FindAmong(characters);

        Assert.Equal(new[] { ladysShoe, dress }, womensItems.OrderBy(item => item.Value));
    }

    private static IEnumerable<(bool IsFemale, IEnumerable<ItemObject> Items)> Characters(bool isFemale, int count,
        params ItemObject[] items) =>
        Enumerable.Repeat((isFemale, (IEnumerable<ItemObject>)items), count);
}
