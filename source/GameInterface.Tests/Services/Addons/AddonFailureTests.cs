using Autofac;
using Common;
using Common.Commands;
using Common.Messaging;
using Common.Network;
using Common.Serialization;
using Coop.Api.AutoSync;
using Coop.Api.Messaging;
using GameInterface.AutoSync;
using GameInterface.Registry.Auto;
using GameInterface.Services.Addons;
using GameInterface.Services.Modules;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using GameInterface.Registry;
using Moq;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace GameInterface.Tests.Services.Addons;

/// <summary>Covers that a broken coop addon, loaded from a real assembly, leaves co-op's own types running.</summary>
public class AddonFailureTests : IDisposable
{
    private const string AddonFile = "Broken.CoopAddon.dll";

    private const string Usings = @"
using Coop.Api;
using Coop.Api.AutoSync;
using Coop.Api.Commands;
using Coop.Api.Messaging;
using System;
using System.Collections.Generic;
using System.Reflection;
";

    private const string WorkingAddonClass = @"
public class Addon : CoopAddon { public override int ApiVersion => CurrentApiVersion; }
";

    private readonly string module = Path.Combine(Path.GetTempPath(), $"addon-failure-{Guid.NewGuid():N}");
    private readonly MessageBroker messageBroker = new MessageBroker();
    private CoopAddonHost addonHost;

    // A loaded assembly keeps its file locked, which doesn't matter for the next test.
    public void Dispose()
    {
        try { Directory.Delete(module, recursive: true); }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    // What it registered before throwing would otherwise be half of a skipped addon in the session.
    [Fact]
    public void RegisterThrows_SkipsTheAddonAndWhatItRegistered()
    {
        using var container = BuildContainer(@"
public class Addon : CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
    public override void Register(ICoopAddonRegistrar registrar)
    {
        registrar.RegisterSingleton<IDisposable, Pinger>();
        throw new InvalidOperationException(""register failed"");
    }
}
public class Pinger : IDisposable { public void Dispose() { } }");

        Assert.Empty(container.Resolve<ILoadedCoopAddons>().Names);
        Assert.False(container.IsRegistered<IDisposable>());
        AssertSkipped(container, "register failed");
        AssertCoopHandlerRuns(container);
    }

    [Fact]
    public void TwoAddonClasses_RegistersTheAssemblyOnceAndListsTheSecond()
    {
        using var container = BuildContainer(@"
public class FirstAddon : CoopAddon { public override int ApiVersion => CurrentApiVersion; }
public class SecondAddon : CoopAddon { public override int ApiVersion => CurrentApiVersion; }
");

        Assert.Single(container.Resolve<ILoadedCoopAddons>().Names);
        Assert.Single(container.Resolve<IEnumerable<AddonPatchRegistration>>());
        AssertSkipped(container, "SecondAddon is ignored");
        AssertCoopHandlerRuns(container);
    }

    // The field is valid, so without undoing it half of the skipped class would still sync.
    [Fact]
    public void AutoSyncThrowsHalfway_SyncsNoneOfItsMembers()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
namespace Broken { public class Thing { public int Total; public int ReadOnly => Total; } }
public class ThingSync : IAutoSync
{
    public ThingSync(IAutoSyncRegistry registry)
    {
        registry.AddField((Broken.Thing thing) => thing.Total);
        registry.AddProperty((Broken.Thing thing) => thing.ReadOnly);
    }
}");

        Assert.Empty(container.Resolve<AutoSyncRegistry>().Registrations);
        AssertSkipped(container, "ReadOnly of type System.Int32, because it has no setter");
        AssertCoopHandlerRuns(container);
    }

    // Autofac would throw for it when the container is built, after every addon catch.
    [Fact]
    public void HandlerHasNoPublicConstructor_SkipsOnlyThatHandler()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
public class PingHandler : IHandler { internal PingHandler() { } public void Dispose() { } }");

        Assert.Single(container.Resolve<ILoadedCoopAddons>().Names);
        AssertSkipped(container, "PingHandler needs to be a non-abstract class with a public constructor");
        AssertCoopHandlerRuns(container);
    }

    [Fact]
    public void RegisteredServiceHasNoPublicConstructor_SkipsTheAddon()
    {
        using var container = BuildContainer(@"
public class Addon : CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
    public override void Register(ICoopAddonRegistrar registrar) => registrar.RegisterSingleton<IDisposable, Pinger>();
}
public class Pinger : IDisposable { internal Pinger() { } public void Dispose() { } }");

        Assert.Empty(container.Resolve<ILoadedCoopAddons>().Names);
        AssertSkipped(container, "Pinger needs to be a non-abstract class with a public constructor");
        AssertCoopHandlerRuns(container);
    }

    // The factory asks about a type by whether it's managed, so a skipped registry's type must not be.
    [Theory]
    [InlineData("DestroyMethods => new MethodBase[] { typeof(Thing).GetMethod(\"Misspelled\") }", "ThingRegistry.DestroyMethods has a null method")]
    [InlineData("Constructors => new MethodBase[] { typeof(Thing).GetConstructor(new[] { typeof(int) }) }", "ThingRegistry.Constructors has a null method")]
    [InlineData("Constructors => typeof(string).GetConstructors()", "Constructor does not match type Thing")]
    [InlineData("DestroyMethods => new MethodBase[] { typeof(Thing).GetMethod(\"Destroy\") }", "can't have Thing.Destroy, because it's static")]
    [InlineData("DestroyMethods => new MethodBase[] { typeof(ThingRegistry).GetMethod(\"RegisterAllObjects\") }", "because it isn't a method of Thing")]
    public void RegistryHasAnInvalidMethod_IsSkippedBeforeItJoinsTheFactory(string property, string reason)
    {
        using var container = BuildContainer(WorkingAddonClass + $@"
public class Thing {{ public static void Destroy(Thing thing) {{ }} }}
public class ThingRegistry : CoopObjectRegistry<Thing>
{{
    public override IEnumerable<MethodBase> {property};
    public override void RegisterAllObjects(Action<string, Thing> registerExisting) => registerExisting(""first"", new Thing());
}}");
        var factory = container.Resolve<IAutoRegistryFactory>();

        factory.RegisterAll();

        AssertSkipped(container, reason);
        var addonAssembly = addonHost.LoadAddons().Addons.Single().GetType().Assembly;
        Assert.False(factory.IsManaged(addonAssembly.GetType("Thing")));
        Mock.Get(container.Resolve<IObjectManager>()).Verify(manager => manager.AddExisting(It.IsAny<string>(), It.IsAny<object>()), Times.Never);
    }

    [Fact]
    public void RegistryDestroyMethodsOnItsTypeAndASubclass_Load()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
public class Thing { public void Close() { } }
public class Chest : Thing { public void Smash() { } }
public class ThingRegistry : CoopObjectRegistry<Thing>
{
    public override IEnumerable<MethodBase> DestroyMethods => new MethodBase[] { typeof(Thing).GetMethod(""Close""), typeof(Chest).GetMethod(""Smash"") };
}");
        var factory = container.Resolve<IAutoRegistryFactory>();

        Assert.Empty(container.Resolve<ILoadedCoopAddons>().Skipped);
        var addonAssembly = addonHost.LoadAddons().Addons.Single().GetType().Assembly;
        Assert.True(factory.IsManaged(addonAssembly.GetType("Thing")));
    }

    // The addon's registries are created before its auto syncs, so the dictionary check sees the type its registry manages.
    [Fact]
    public void AutoSyncDictionaryOfARegistryType_Loads()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
namespace Boards
{
    public class Thing { }
    public class Shelf { public Dictionary<int, Thing> Things; }
}
public class ThingRegistry : CoopObjectRegistry<Boards.Thing> { }
public class ShelfSync : IAutoSync
{
    public ShelfSync(IAutoSyncRegistry registry) => registry.AddField((Boards.Shelf shelf) => shelf.Things);
}");

        Assert.Empty(container.Resolve<ILoadedCoopAddons>().Skipped);
        Assert.Single(container.Resolve<AutoSyncRegistry>().Registrations);
    }

    // Server start, client loading and every join run all registries in one loop.
    [Fact]
    public void RegisterAllObjectsThrows_CoopRegistriesStillRegister()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
public class Thing { }
public class ThingRegistry : CoopObjectRegistry<Thing>
{
    public override void RegisterAllObjects(Action<string, Thing> registerExisting)
    {
        registerExisting(""first"", new Thing());
        throw new InvalidOperationException(""registering failed"");
    }
}");
        // Created after the addon's registry, so it runs after it
        var coopRegistry = container.Resolve<CoopOwnRegistry>();
        var factory = container.Resolve<IAutoRegistryFactory>();

        factory.RegisterAll();
        factory.BuildIdRemap(new Dictionary<string, string>());

        Assert.Equal(2, coopRegistry.RegisterCount);
        // Both calls failed, and the list shows the reason once
        AssertSkipped(container, "ThingRegistry.RegisterAllObjects threw registering failed");
        Mock.Get(container.Resolve<IObjectManager>()).Verify(manager => manager.AddExisting("Thing_first", It.IsAny<object>()), Times.Once);
    }

    // The command is created by the registry, after the addon is listed as loaded.
    [Fact]
    public void CommandThrowsWhenCreated_IsListed()
    {
        using var container = BuildContainer(WorkingAddonClass + @"
public class PingCommand : ICoopCommand
{
    public PingCommand() => throw new InvalidOperationException(""command failed"");
    public string Prefix => ""coop.broken"";
    public string Name => ""ping"";
    public string Description => ""Pings."";
    public CoopCommandSide Side => CoopCommandSide.Both;
    public IExpectedArgs[] ExpectedArgs => Array.Empty<IExpectedArgs>();
    public CoopCommandResult ProcessCommand(ICoopCommandArgs args) => null;
}");

        Assert.Empty(container.Resolve<ICoopCommandRegistry>().Commands.Where(command => command.FullName != "coop.addons.list"));
        AssertSkipped(container, "adding command PingCommand threw command failed");
    }

    // Autofac disposes the addon's types first and stops at the first exception.
    [Fact]
    public void AddonTypesThrowOnDispose_CoopHandlersAreStillDisposed()
    {
        var container = BuildContainer(@"
public class Addon : CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
    public override void Register(ICoopAddonRegistrar registrar)
    {
        registrar.RegisterSingleton<BrokenSingleton, BrokenSingleton>();
        registrar.RegisterTransient<BrokenTransient, BrokenTransient>();
    }
}
public class BrokenSingleton : IDisposable
{
    public void Dispose() => throw new InvalidOperationException(""dispose failed"");
}
public class BrokenTransient : IDisposable
{
    public void Dispose() => throw new InvalidOperationException(""dispose failed"");
}
public class BrokenCoopHandler : CoopHandler
{
    public BrokenCoopHandler(IMessageBroker messageBroker, ICoopRole role, ICoopGameThread gameThread)
        : base(messageBroker, role, gameThread) { }
    protected override void OnDispose() => throw new InvalidOperationException(""dispose failed"");
}
public class BrokenHandler : IHandler
{
    public BrokenHandler(BrokenSingleton singleton, BrokenTransient transient) { }
    public void Dispose() => throw new InvalidOperationException(""dispose failed"");
}");
        var coopHandler = container.Resolve<CoopOwnHandler>();
        Assert.Empty(container.Resolve<ILoadedCoopAddons>().Skipped);

        container.Dispose();

        messageBroker.Publish(this, new ProbeEvent());
        Assert.Equal(0, coopHandler.ReceivedCount);
    }

    // Co-op's own types register first, as in CoopartiveMultiplayerExperience.
    private IContainer BuildContainer(string addonSource)
    {
        AddonCompiler.Compile(Path.Combine(module, "bin", "Win64_Shipping_Client", AddonFile), Usings + addonSource);

        var assemblyLoader = new OptionalAssemblyLoader();
        var addonLoader = new CoopAddonLoader(
            () => new[] { ("Broken", module) }, new AddonFileFinder("Win64_Shipping_Client", assemblyLoader), assemblyLoader);
        var builder = new ContainerBuilder();
        builder.RegisterInstance(addonLoader).As<ICoopAddonLoader>();
        // Outlives the container, like the static broker co-op registers
        builder.RegisterInstance(messageBroker).As<IMessageBroker>().ExternallyOwned();
        builder.RegisterInstance(Mock.Of<INetwork>());
        builder.RegisterInstance(Mock.Of<IObjectManager>());
        builder.RegisterInstance(Mock.Of<IPlayerManager>());
        builder.RegisterInstance(Mock.Of<ILogger>());
        builder.RegisterInstance(Mock.Of<IAutoSyncPatchCollector>());
        builder.RegisterInstance(Mock.Of<ISerializableTypeMapper>());
        builder.RegisterInstance(Mock.Of<IRegistryCollection>(collection => collection.RegistryMap == new Dictionary<Type, IRegistry>()));
        builder.RegisterType<AutoRegistryFactory>().As<IAutoRegistryFactory>().SingleInstance();
        builder.RegisterType<AutoSyncRegistry>().AsSelf().As<IAutoSyncRegistry>().SingleInstance();
        builder.RegisterType<CoopCommandRegistry>().As<ICoopCommandRegistry>().SingleInstance();
        builder.RegisterType<CoopOwnHandler>().AsSelf().SingleInstance().AutoActivate();
        builder.RegisterType<CoopOwnRegistry>().SingleInstance();
        addonHost = new CoopAddonHost(addonLoader);
        builder.RegisterModule(new AddonAssemblyModule(addonHost));
        return builder.Build();
    }

    private static void AssertSkipped(IContainer container, string reason)
    {
        var skip = Assert.Single(container.Resolve<ILoadedCoopAddons>().Skipped);
        Assert.Equal(AddonFile, skip.File);
        Assert.Contains(reason, skip.Reason);
    }

    private void AssertCoopHandlerRuns(IContainer container)
    {
        messageBroker.Publish(this, new ProbeEvent());

        Assert.Equal(1, container.Resolve<CoopOwnHandler>().ReceivedCount);
    }

    private sealed class ProbeEvent : IEvent
    {
    }

    /// <summary>Stands in for one of co-op's own handlers.</summary>
    private sealed class CoopOwnHandler : IHandler
    {
        private readonly IMessageBroker messageBroker;

        public CoopOwnHandler(IMessageBroker messageBroker)
        {
            this.messageBroker = messageBroker;
            messageBroker.Subscribe<ProbeEvent>(Handle);
        }

        public int ReceivedCount { get; private set; }

        public void Dispose() => messageBroker.Unsubscribe<ProbeEvent>(Handle);

        private void Handle(MessagePayload<ProbeEvent> payload) => ReceivedCount++;
    }

    private sealed class CoopOwnObject
    {
    }

    /// <summary>Stands in for one of co-op's own registries.</summary>
    private sealed class CoopOwnRegistry : AutoRegistryBase<CoopOwnObject>
    {
        public CoopOwnRegistry(ILogger logger, IAutoRegistryFactory autoRegistryFactory, IObjectManager objectManager)
            : base(logger, autoRegistryFactory, objectManager)
        {
        }

        public int RegisterCount { get; private set; }

        public override IEnumerable<MethodBase> Constructors => Array.Empty<MethodBase>();
        public override IEnumerable<MethodBase> DestroyMethods => Array.Empty<MethodBase>();
        public override void RegisterAllObjects() => RegisterCount++;
        public override void OnClientCreated(CoopOwnObject obj, string id) { }
        public override void OnClientDestroyed(CoopOwnObject obj, string id) { }
        public override void OnServerCreated(CoopOwnObject obj, string id) { }
        public override void OnServerDestroyed(CoopOwnObject obj, string id) { }
    }
}
