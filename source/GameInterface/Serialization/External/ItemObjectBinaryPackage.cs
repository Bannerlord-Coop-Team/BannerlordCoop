using Common.Logging;
using Serilog;
using System;
using TaleWorlds.Core;

namespace GameInterface.Serialization.External
{
    [Serializable]
    public class ItemObjectBinaryPackage : BinaryPackageBase<ItemObject>
    {
        private static readonly ILogger StaticLogger = LogManager.GetLogger<ItemObjectBinaryPackage>();

        public string stringId;

        public ItemObjectBinaryPackage(ItemObject obj, IBinaryPackageFactory binaryPackageFactory) : base(obj, binaryPackageFactory)
        {
        }

        protected override void PackInternal()
        {
            stringId = ResolveId(Object);

            // The receiver resolves a registered item by id and never reads its fields
            if (stringId != null) return;

            base.PackFields();
        }

        protected override void UnpackInternal()
        {
            // An id-only package has no fields, so a receiver missing the item gets null rather than a blank item
            if (stringId != null)
            {
                Object = ResolveObject<ItemObject>(stringId);
                if (Object == null) StaticLogger.Warning("Item {ItemId} is not registered on this side, so it unpacks as null", stringId);
                return;
            }

            base.UnpackFields();
        }
    }
}
