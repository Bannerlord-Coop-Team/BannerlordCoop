using GameInterface.Registry.Auto;
using GameInterface.Services.ItemObjects;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.ItemObjects;

public class ItemObjectRegistryGameListTests
{
    [Fact]
    public void ListedItem_UnderItsId_IsGameListItem()
    {
        var item = new ItemObject("listed_item_2131");

        Assert.True(ItemObjectRegistry.IsGameListItem(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void CreatedItem_IsNotGameListItem()
    {
        var item = new ItemObject(AutoRegistryFactory.CreatedIdPrefix + "2131");

        Assert.False(ItemObjectRegistry.IsGameListItem(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void CoopIdNotPrefixPlusStringId_IsNotGameListItem()
    {
        var item = new ItemObject("mismatched_id_item_2131");

        Assert.False(ItemObjectRegistry.IsGameListItem(
            item, ItemObjectRegistry.IdPrefix + AutoRegistryFactory.CreatedIdPrefix + "7", item));
    }

    [Fact]
    public void PlayerCraftedItem_IsNotGameListItem()
    {
        var item = new ItemObject("crafted_item_2131");
        ItemObject.InitAsPlayerCraftedItem(ref item);

        Assert.False(ItemObjectRegistry.IsGameListItem(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void OtherObjectListedUnderItsStringId_IsNotGameListItem()
    {
        var listedItem = new ItemObject("same_id_item_2131");
        var item = new ItemObject("same_id_item_2131");

        Assert.False(ItemObjectRegistry.IsGameListItem(item, ItemObjectRegistry.IdPrefix + item.StringId, listedItem));
    }

    [Fact]
    public void NothingListedUnderItsStringId_IsNotGameListItem()
    {
        var item = new ItemObject("unlisted_item_2131");

        Assert.False(ItemObjectRegistry.IsGameListItem(item, ItemObjectRegistry.IdPrefix + item.StringId, null));
    }
}
