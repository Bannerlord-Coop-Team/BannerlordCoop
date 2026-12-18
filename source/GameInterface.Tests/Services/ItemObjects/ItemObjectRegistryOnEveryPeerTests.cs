using GameInterface.Registry.Auto;
using GameInterface.Services.ItemObjects;
using TaleWorlds.Core;
using Xunit;

namespace GameInterface.Tests.Services.ItemObjects;

public class ItemObjectRegistryOnEveryPeerTests
{
    [Fact]
    public void ListedItem_UnderItsId_IsOnEveryPeer()
    {
        var item = new ItemObject("listed_item_2131");

        Assert.True(ItemObjectRegistry.IsOnEveryPeer(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void CreatedItem_IsNotOnEveryPeer()
    {
        var item = new ItemObject(AutoRegistryFactory.CreatedIdPrefix + "2131");

        Assert.False(ItemObjectRegistry.IsOnEveryPeer(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void CoopIdNotPrefixPlusStringId_IsNotOnEveryPeer()
    {
        var item = new ItemObject("mismatched_id_item_2131");

        Assert.False(ItemObjectRegistry.IsOnEveryPeer(
            item, ItemObjectRegistry.IdPrefix + AutoRegistryFactory.CreatedIdPrefix + "7", item));
    }

    [Fact]
    public void PlayerCraftedItem_IsNotOnEveryPeer()
    {
        var item = new ItemObject("crafted_item_2131");
        ItemObject.InitAsPlayerCraftedItem(ref item);

        Assert.False(ItemObjectRegistry.IsOnEveryPeer(item, ItemObjectRegistry.IdPrefix + item.StringId, item));
    }

    [Fact]
    public void OtherObjectListedUnderItsStringId_IsNotOnEveryPeer()
    {
        var listedItem = new ItemObject("same_id_item_2131");
        var item = new ItemObject("same_id_item_2131");

        Assert.False(ItemObjectRegistry.IsOnEveryPeer(item, ItemObjectRegistry.IdPrefix + item.StringId, listedItem));
    }

    [Fact]
    public void NothingListedUnderItsStringId_IsNotOnEveryPeer()
    {
        var item = new ItemObject("unlisted_item_2131");

        Assert.False(ItemObjectRegistry.IsOnEveryPeer(item, ItemObjectRegistry.IdPrefix + item.StringId, null));
    }
}
