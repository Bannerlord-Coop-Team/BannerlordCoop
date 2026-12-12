using Autofac;
using Common.Serialization;
using GameInterface.Serialization;
using GameInterface.Serialization.External;
using GameInterface.Services.ItemObjects;
using GameInterface.Services.ObjectManager;
using GameInterface.Tests.Bootstrap;
using GameInterface.Tests.Bootstrap.Modules;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;
using Xunit;

namespace GameInterface.Tests.Serialization.SerializerTests
{
    [Collection(nameof(MBObjectManagerCollection))]
    public class ItemRosterSerializationTest
    {
        ILifetimeScope container;
        public ItemRosterSerializationTest()
        {
            GameBootStrap.Initialize();

            container = SerializationTestContainer.BeginScope();
        }

        [Fact]
        public void ItemRoster_Full_Serialization()
        {
            ItemObject itemobj = MBObjectManager.Instance.CreateObject<ItemObject>();
            ItemRoster itemRoster = new ItemRoster
            {
                new ItemRosterElement(new EquipmentElement(itemobj), 1)
            };
            var factory = container.Resolve<IBinaryPackageFactory>();
            ItemRosterBinaryPackage package = new ItemRosterBinaryPackage(itemRoster, factory);

            package.Pack();

            byte[] bytes = BinaryPackageSerializer.Serialize(package);

            Assert.NotEmpty(bytes);

            object obj = BinaryPackageSerializer.Deserialize(bytes);

            Assert.IsType<ItemRosterBinaryPackage>(obj);

            ItemRosterBinaryPackage returnedPackage = (ItemRosterBinaryPackage)obj;

            var deserializeFactory = container.Resolve<IBinaryPackageFactory>();
            ItemRoster newRoster = returnedPackage.Unpack<ItemRoster>(deserializeFactory);

            Assert.Equal(itemRoster.Count, newRoster.Count);
            Assert.Equal(newRoster.ToString(), itemRoster.ToString());
        }

        [Fact]
        public void ItemRoster_Unpack_RebuildsCachedFood()
        {
            ItemObject grain = MBObjectManager.Instance.CreateObject<ItemObject>();
            grain.IsFood = true;
            grain.Value = 10;
            ItemRoster itemRoster = new ItemRoster
            {
                new ItemRosterElement(new EquipmentElement(grain), 3)
            };
            var factory = container.Resolve<IBinaryPackageFactory>();
            ItemRosterBinaryPackage package = new ItemRosterBinaryPackage(itemRoster, factory);
            package.Pack();

            byte[] bytes = BinaryPackageSerializer.Serialize(package);
            var returnedPackage = (ItemRosterBinaryPackage)BinaryPackageSerializer.Deserialize(bytes);
            ItemRoster newRoster = returnedPackage.Unpack<ItemRoster>(container.Resolve<IBinaryPackageFactory>());

            Assert.Equal(3, newRoster.TotalFood);
            Assert.Equal(1, newRoster.FoodVariety);
            Assert.Equal(30, newRoster.TotalValue);
        }

        [Fact]
        public void ItemRoster_Unpack_DropsItemsMissingOnReceiver()
        {
            var objectManager = container.Resolve<IObjectManager>();
            ItemObject grain = MBObjectManager.Instance.CreateObject<ItemObject>();
            grain.Value = 10;
            ItemObject missing = MBObjectManager.Instance.CreateObject<ItemObject>();
            missing.Value = 1000;
            ItemObject fish = MBObjectManager.Instance.CreateObject<ItemObject>();
            fish.Value = 4;
            try
            {
                // A game-list item packs as its id alone, so removing it here leaves the receiver without it
                Assert.True(objectManager.AddExisting(ItemObjectRegistry.IdPrefix + missing.StringId, missing));
                ItemRoster itemRoster = new ItemRoster
                {
                    new ItemRosterElement(new EquipmentElement(grain), 3),
                    new ItemRosterElement(new EquipmentElement(missing), 2),
                    new ItemRosterElement(new EquipmentElement(fish), 5),
                };
                var factory = container.Resolve<IBinaryPackageFactory>();
                byte[] bytes = BinaryPackageSerializer.Serialize(factory.GetBinaryPackage(itemRoster));
                Assert.True(objectManager.Remove(missing));

                var returnedPackage = BinaryPackageSerializer.Deserialize<ItemRosterBinaryPackage>(bytes);
                ItemRoster newRoster = returnedPackage.Unpack<ItemRoster>(container.Resolve<IBinaryPackageFactory>());

                Assert.Equal(2, newRoster.Count);
                Assert.Equal(3, newRoster.GetElementNumber(0));
                Assert.Equal(5, newRoster.GetElementNumber(1));
                Assert.Equal(50, newRoster.TotalValue);
            }
            finally
            {
                MBObjectManager.Instance.UnregisterObject(grain);
                MBObjectManager.Instance.UnregisterObject(missing);
                MBObjectManager.Instance.UnregisterObject(fish);
            }
        }
    }
}
