using Autofac;
using Coop.Api.Messaging;
using Common.Network;
using Common.Serialization;
using GameInterface.AutoSync;
using GameInterface.Registry;
using GameInterface.Serialization;
using GameInterface.Services.Entity;
using GameInterface.Services.ItemObjects;
using GameInterface.Services.MapEvents.Initialization;
using GameInterface.Services.MapEvents.Participation;
using GameInterface.Services.ObjectManager;
using Moq;
using Serilog;

namespace GameInterface.Tests.Bootstrap.Modules
{
    internal class SerializationTestModule : Module
    {
        protected override void Load(ContainerBuilder builder)
        {
            var logger = new LoggerConfiguration().CreateLogger();

            base.Load(builder);
            builder.RegisterType<BinaryPackageFactory>().As<IBinaryPackageFactory>();
            // One per test scope, so items a test lists never reach another test
            builder.RegisterType<FakeGameItemList>().AsSelf().As<IGameItemList>().InstancePerLifetimeScope();

            builder.RegisterInstance(logger).As<ILogger>();
            builder.RegisterInstance(new Mock<IMessageBroker>().Object).As<IMessageBroker>();
            builder.RegisterModule<ObjectManagerModule>();

            builder.RegisterInstance(new Mock<INetwork>().Object).As<INetwork>();
            builder.RegisterInstance(new Mock<IAutoSyncPatchCollector>().Object).As<IAutoSyncPatchCollector>();
            builder.RegisterInstance(new Mock<ISerializableTypeMapper>().Object).As<ISerializableTypeMapper>();
            builder.RegisterInstance(new Mock<IControllerIdProvider>().Object).As<IControllerIdProvider>();
            builder.RegisterInstance(new Mock<IMapEventInitializationBarrier>().Object).As<IMapEventInitializationBarrier>();
            builder.RegisterType<ScriptedBattleTracker>().As<IScriptedBattleTracker>().SingleInstance();
            builder.RegisterModule<RegistryModule>();
        }
    }
}
