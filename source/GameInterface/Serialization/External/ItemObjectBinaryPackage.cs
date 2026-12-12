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
            // Created_ is the id AutoRegistryHandler gives a runtime item, which a peer may not have created yet
            bool onEveryPeer = stringId == "ItemObject_" + Object.StringId &&
                               !Object.StringId.StartsWith("Created_") &&
                               MBObjectManager.Instance?.GetObject<ItemObject>(Object.StringId) == Object;
            if (onEveryPeer) return;

            base.PackFields();
        }

        protected override void UnpackInternal()
        {
            // An id-only package has no fields to fall back on, so a receiver missing the item logs it and gets null
            if (stringId != null && StoredFields.Count == 0)
            {
                _ = BinaryPackageFactory.ObjectManager.TryGetObjectWithLogging(stringId, out Object);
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
