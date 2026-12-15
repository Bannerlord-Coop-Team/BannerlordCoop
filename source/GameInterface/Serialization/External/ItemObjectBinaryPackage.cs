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

            // Every peer has the game's item list, so send those items as their id only
            ItemObject listedItem = Object.StringId == null ? null : MBObjectManager.Instance?.GetObject<ItemObject>(Object.StringId);
            if (ItemObjectRegistry.IsGameListItem(Object, stringId, listedItem)) return;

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
