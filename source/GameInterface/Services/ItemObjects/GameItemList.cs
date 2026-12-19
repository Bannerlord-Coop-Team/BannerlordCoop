using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Services.ItemObjects;

/// <summary>Looks up an item in the game's item list by StringId. Crafted and runtime items are listed too,
/// so <see cref="ItemObjectRegistry.IsOnEveryPeer"/> decides what every peer has.</summary>
public interface IGameItemList
{
    ItemObject GetItem(string stringId);
}

/// <inheritdoc cref="IGameItemList"/>
public class GameItemList : IGameItemList
{
    public ItemObject GetItem(string stringId) =>
        stringId == null ? null : MBObjectManager.Instance?.GetObject<ItemObject>(stringId);
}
