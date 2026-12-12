using Autofac;
using Common.Serialization;
using GameInterface.Serialization;
using GameInterface.Serialization.External;
using GameInterface.Services.ObjectManager;
using GameInterface.Tests.Bootstrap;
using GameInterface.Tests.Bootstrap.Modules;
using System.Runtime.Serialization;
using System.Text;
using TaleWorlds.Core;
using TaleWorlds.Library;
using Xunit;
using static TaleWorlds.Core.WeaponComponentData;

namespace GameInterface.Tests.Serialization.SerializerTests
{
    public class ItemObjectSerializationTest
    {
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
        public void ItemObject_StringId_Serialization()
        {
            var objectManager = container.Resolve<IObjectManager>();
            ItemObject itemObject = new ItemObject("My Item");
            itemObject.AddWeapon(new WeaponComponentData(itemObject), new ItemModifierGroup());

            objectManager.AddExisting(itemObject.StringId, itemObject);

            var factory = container.Resolve<IBinaryPackageFactory>();
            ItemObjectBinaryPackage package = new ItemObjectBinaryPackage(itemObject, factory);

            package.Pack();

            byte[] bytes = BinaryPackageSerializer.Serialize(package);

            Assert.NotEmpty(bytes);
            // The receiver resolves a registered item by id, so its fields must stay out of the payload
            Assert.DoesNotContain(nameof(WeaponComponentBinaryPackage), Encoding.UTF8.GetString(bytes));

            object obj = BinaryPackageSerializer.Deserialize(bytes);

            Assert.IsType<ItemObjectBinaryPackage>(obj);

            ItemObjectBinaryPackage returnedPackage = (ItemObjectBinaryPackage)obj;

            var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
            ItemObject newItemObject = returnedPackage.Unpack<ItemObject>(deserializeFactory);

            Assert.Same(itemObject, newItemObject);
        }

        [Fact]
        public void ItemObject_StringId_MissingOnReceiver_UnpacksNull()
        {
            var objectManager = container.Resolve<IObjectManager>();
            ItemObject itemObject = new ItemObject("My Missing Item");

            objectManager.AddExisting(itemObject.StringId, itemObject);

            var factory = container.Resolve<IBinaryPackageFactory>();
            byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemObject));

            objectManager.Remove(itemObject);

            ItemObjectBinaryPackage returnedPackage = BinaryPackageSerializer.Deserialize<ItemObjectBinaryPackage>(bytes);

            var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
            Assert.Null(returnedPackage.Unpack<ItemObject>(deserializeFactory));
        }
    }
}
