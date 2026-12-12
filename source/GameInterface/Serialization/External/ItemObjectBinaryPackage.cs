using GameInterface.Registry.Auto;
using GameInterface.Services.ItemObjects;
using System;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace GameInterface.Serialization.External
{
    [Serializable]
    public class ItemObjectBinaryPackage : BinaryPackageBase<ItemObject>
    {

        public string stringId;

        public ItemObjectBinaryPackage(ItemObject obj, IBinaryPackageFactory binaryPackageFactory) : base(obj, binaryPackageFactory)
        {
        }

        protected override void PackInternal()
        {
            stringId = ResolveId(Object);

            // Only the game's item list (ItemObjectRegistry.RegisterAllObjects) is on every peer, so send those as their id.
            // A Created_ runtime item (AutoRegistryHandler) or a player crafted item may be missing on a peer, so it keeps its fields.
            // A receiver that still misses a game list item gets null, and ItemRosterBinaryPackage drops it
            bool isGameListItem = stringId == ItemObjectRegistry.IdPrefix + Object.StringId &&
                                  !Object.StringId.StartsWith(AutoRegistryFactory.CreatedIdPrefix, StringComparison.Ordinal) &&
                                  !Object.IsCraftedByPlayer &&
                                  MBObjectManager.Instance?.GetObject<ItemObject>(Object.StringId) == Object;
            if (isGameListItem) return;

            base.PackFields();
        }

        protected override void UnpackInternal()
        {
            // An id-only package has no fields to fall back on, so a miss logs and leaves Object null
            bool idOnly = StoredFields.Count == 0;
            if (idOnly)
            {
                Object = BinaryPackageFactory.ObjectManager.TryGetObjectWithLogging(stringId, out ItemObject item) ? item : null;
                return;
            }

            var resolvedObj = ResolveObject<ItemObject>(stringId);
            if (resolvedObj != null)
            {
                Object = resolvedObj;
                return;
            }

            base.UnpackFields();
        }
    }
}
