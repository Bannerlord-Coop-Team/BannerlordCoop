using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Services.ItemObjects;

/// <summary>Looks up the game's own item list, which every peer loads from its modules.</summary>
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
