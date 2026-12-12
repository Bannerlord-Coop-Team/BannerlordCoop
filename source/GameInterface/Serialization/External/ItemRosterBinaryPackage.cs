using Common.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;

namespace GameInterface.Serialization.External
{
    [Serializable]
    public class ItemRosterBinaryPackage : BinaryPackageBase<ItemRoster>
    {
        public ItemRosterBinaryPackage(ItemRoster obj, IBinaryPackageFactory binaryPackageFactory) : base(obj, binaryPackageFactory)
        {
        }

        // The base Logger is NonSerialized, so it is null on a package that was deserialized
        private static new readonly ILogger Logger = LogManager.GetLogger<ItemRosterBinaryPackage>();

        static readonly HashSet<string> excludes = new HashSet<string>
        {
            "<VersionNo>k__BackingField",
            "<TotalValue>k__BackingField",
            "<TradeGoodsTotalValue>k__BackingField",
            "<TotalFood>k__BackingField",
            "<NumberOfPackAnimals>k__BackingField",
            "<NumberOfMounts>k__BackingField",
            "<NumberOfLivestockAnimals>k__BackingField",
            "<FoodVariety>k__BackingField",
            "_rosterUpdatedEvent"
        };

        protected override void PackInternal()
        {
            base.PackFields(excludes);
        }

        protected override void UnpackInternal()
        {
            base.UnpackFields();

            // An item sent as its id is null here when this peer lacks it, so drop it rather than fail the whole unpack
            int kept = 0;
            for (int i = 0; i < Object._count; i++)
            {
                if (Object._data[i].EquipmentElement.Item != null)
                    Object._data[kept++] = Object._data[i];
            }

            if (kept < Object._count)
            {
                Logger.Error("Dropped {Count} item roster elements whose item is missing on this peer", Object._count - kept);
                for (int i = kept; i < Object._count; i++)
                    Object._data[i] = ItemRosterElement.Invalid;
                Object._count = kept;
            }

            // The cached totals are excluded above, so rebuild them from _data like vanilla's DeserializeFrom does
            Object.CalculateCachedStats();
        }
    }
}
