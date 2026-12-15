using GameInterface.Services.ItemObjects;
using System;
using TaleWorlds.Core;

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
            ItemObject listedItem = BinaryPackageFactory.GameItemList.GetItem(Object.StringId);
            if (ItemObjectRegistry.IsOnEveryPeer(Object, stringId, listedItem)) return;

            base.PackFields();
        }

        protected override void UnpackInternal()
        {
            // An id-only package has no fields to fall back on, so a miss logs and leaves Object null
            bool idOnly = StoredFields.Count == 0;
            if (idOnly)
            {
                BinaryPackageFactory.ObjectManager.TryGetObjectWithLogging(stringId, out Object);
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
