using Autofac;
using Common.Serialization;
using GameInterface.Registry.Auto;
using GameInterface.Serialization;
using GameInterface.Serialization.External;
using GameInterface.Services.ObjectManager;
using GameInterface.Tests.Bootstrap;
using GameInterface.Tests.Bootstrap.Modules;
using System.Runtime.Serialization;
using System.Text;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.ObjectSystem;
using Xunit;
using static TaleWorlds.Core.WeaponComponentData;

namespace GameInterface.Tests.Serialization.SerializerTests
{
    [Collection(nameof(MBObjectManagerCollection))]
    public class ItemObjectSerializationTest
    {
        // The id ItemObjectRegistry gives an item from the game's list
        private const string ItemIdPrefix = "ItemObject_";

        ILifetimeScope container;
        public ItemObjectSerializationTest()
        {
            GameBootStrap.Initialize();

            container = SerializationTestContainer.BeginScope();
        }

        [Fact]
        public void ItemObject_Serialize()
        {
            ItemObject itemObject = (ItemObject)FormatterServices.GetUninitializedObject(typeof(ItemObject));

            var factory = container.Resolve<IBinaryPackageFactory>();
            ItemObjectBinaryPackage package = new ItemObjectBinaryPackage(itemObject, factory);

            package.Pack();

            byte[] bytes = BinaryPackageSerializer.Serialize(package);

            Assert.NotEmpty(bytes);
        }

        [Fact]
        public void ItemObject_Full_Serialization()
        {
            ItemObject itemObject = new ItemObject("myItem");

            WeaponComponentData weaponComponentData = new WeaponComponentData(itemObject);
            weaponComponentData.Init("testName", "Cu", "slicy", new DamageTypes(), new DamageTypes(), 9, 57, 45, 34, 12, 54, 23, 78, 34, "testname", 11, 56, new MatrixFrame(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12), new WeaponClass(), 70, 71, 72, 73, 75, new Vec3(1, 2, 3), new WeaponTiers(), 4);

            itemObject.AddWeapon(weaponComponentData, new ItemModifierGroup());

            var factory = container.Resolve<IBinaryPackageFactory>();

            byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemObject));

            Assert.NotEmpty(bytes);

            object obj = BinaryPackageSerializer.Deserialize(bytes);

            Assert.IsType<ItemObjectBinaryPackage>(obj);

            ItemObjectBinaryPackage returnedPackage = (ItemObjectBinaryPackage)obj;

            var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
            ItemObject newItemObject = returnedPackage.Unpack<ItemObject>(deserializeFactory);

            Assert.Equal(itemObject.Name, newItemObject.Name);
            Assert.Equal(itemObject.MultiMeshName, newItemObject.MultiMeshName);
            Assert.Equal(itemObject.Value, newItemObject.Value);
            Assert.Equal(itemObject.BodyName, newItemObject.BodyName);
        }

        [Fact]
        public void ItemObject_GameListItem_PacksOnlyItsId()
        {
            var objectManager = container.Resolve<IObjectManager>();
            ItemObject itemObject = new ItemObject("My Listed Item");
            itemObject.AddWeapon(new WeaponComponentData(itemObject), new ItemModifierGroup());

            // Registered the way ItemObjectRegistry.RegisterAllObjects registers the game's item list
            MBObjectManager.Instance.RegisterObject(itemObject);
            try
            {
                Assert.True(objectManager.AddExisting(ItemIdPrefix + itemObject.StringId, itemObject));

                var factory = container.Resolve<IBinaryPackageFactory>();
                byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemObject));

                Assert.DoesNotContain(nameof(WeaponComponentBinaryPackage), Encoding.UTF8.GetString(bytes));

                ItemObjectBinaryPackage returnedPackage = BinaryPackageSerializer.Deserialize<ItemObjectBinaryPackage>(bytes);

                var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
                Assert.Same(itemObject, returnedPackage.Unpack<ItemObject>(deserializeFactory));
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(itemObject);
            }
        }

        [Fact]
        public void ItemObject_GameListItem_MissingOnReceiver_UnpacksNull()
        {
            var objectManager = container.Resolve<IObjectManager>();
            ItemObject itemObject = new ItemObject("My Missing Listed Item");

            MBObjectManager.Instance.RegisterObject(itemObject);
            try
            {
                Assert.True(objectManager.AddExisting(ItemIdPrefix + itemObject.StringId, itemObject));

                var factory = container.Resolve<IBinaryPackageFactory>();
                byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemObject));

                Assert.True(objectManager.Remove(itemObject));

                ItemObjectBinaryPackage returnedPackage = BinaryPackageSerializer.Deserialize<ItemObjectBinaryPackage>(bytes);

                var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
                Assert.Null(returnedPackage.Unpack<ItemObject>(deserializeFactory));
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(itemObject);
            }
        }

        [Theory]
        [InlineData(AutoRegistryFactory.CreatedIdPrefix + "2131", ItemIdPrefix + AutoRegistryFactory.CreatedIdPrefix + "2131")]
        [InlineData("crafted_item_2131", ItemIdPrefix + AutoRegistryFactory.CreatedIdPrefix + "7")]
        public void ItemObject_RuntimeItem_MissingOnReceiver_UnpacksFieldCopy(string stringId, string coopId)
        {
            ItemObject itemObject = new ItemObject(stringId);

            MBObjectManager.Instance.RegisterObject(itemObject);

            try
            {
                AssertMissingOnReceiverUnpacksFieldCopy(itemObject, coopId);
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(itemObject);
            }
        }

        [Fact]
        public void ItemObject_PlayerCraftedItem_MissingOnReceiver_UnpacksFieldCopy()
        {
            ItemObject itemObject = new ItemObject("crafted_item_2131");
            ItemObject.InitAsPlayerCraftedItem(ref itemObject);

            // A crafted item loaded from a save is registered like the game's item list
            MBObjectManager.Instance.RegisterObject(itemObject);

            try
            {
                AssertMissingOnReceiverUnpacksFieldCopy(itemObject, ItemIdPrefix + itemObject.StringId);
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(itemObject);
            }
        }

        [Fact]
        public void ItemObject_SameIdAsListedItem_MissingOnReceiver_UnpacksFieldCopy()
        {
            // The game's list holds a different object with this StringId, so this one is not on every peer
            ItemObject listedItem = new ItemObject("same_id_item_2131");
            ItemObject itemObject = new ItemObject("same_id_item_2131");

            MBObjectManager.Instance.RegisterObject(listedItem);

            try
            {
                AssertMissingOnReceiverUnpacksFieldCopy(itemObject, ItemIdPrefix + itemObject.StringId);
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(listedItem);
            }
        }

        private void AssertMissingOnReceiverUnpacksFieldCopy(ItemObject itemObject, string coopId)
        {
            var objectManager = container.Resolve<IObjectManager>();
            itemObject.Value = 2131;
            Assert.True(objectManager.AddExisting(coopId, itemObject));

            var factory = container.Resolve<IBinaryPackageFactory>();
            byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemObject));

            Assert.True(objectManager.Remove(itemObject));

            ItemObjectBinaryPackage returnedPackage = BinaryPackageSerializer.Deserialize<ItemObjectBinaryPackage>(bytes);

            var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
            ItemObject newItemObject = returnedPackage.Unpack<ItemObject>(deserializeFactory);

            Assert.NotNull(newItemObject);
            Assert.NotSame(itemObject, newItemObject);
            Assert.Equal(2131, newItemObject.Value);
        }
    }
}
