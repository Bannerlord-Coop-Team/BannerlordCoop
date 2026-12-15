using GameInterface.Services.ItemObjects;
using System.Collections.Generic;
using TaleWorlds.Core;

namespace GameInterface.Tests.Bootstrap.Modules;

/// <summary>Stands in for the game's item list, so a test lists items without touching MBObjectManager.</summary>
internal class FakeGameItemList : IGameItemList
{
    private readonly Dictionary<string, ItemObject> items = new();

    public void Add(ItemObject item) => items[item.StringId] = item;

    public ItemObject GetItem(string stringId) =>
        stringId != null && items.TryGetValue(stringId, out ItemObject item) ? item : null;
}
