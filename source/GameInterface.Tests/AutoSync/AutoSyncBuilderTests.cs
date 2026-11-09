using Autofac;
using GameInterface.AutoSync;
using GameInterface.AutoSync.Builders;
using GameInterface.Registry.Auto;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Moq;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.AutoSync;

/// <summary>Stands in for a coop addon's own class, which lives in an assembly GameInterface doesnt reference.</summary>
public class AddonOwnedThing
{
    public int Count;
}

public class AutoSyncBuilderTests
{
    // The generated code names the synced type, so the compilation needs that type's assembly.
    [Fact]
    public void Build_FieldOnTypeFromUnreferencedAssembly_Compiles()
    {
        var builder = new ContainerBuilder();
        builder.RegisterAssemblyTypes(typeof(AutoSyncBuilder).Assembly)
            .Where(type => type.Namespace == typeof(AutoSyncBuilder).Namespace && !type.IsAbstract)
            .AsSelf()
            .SingleInstance();
        builder.RegisterType<AutoSyncRegistry>().SingleInstance();
        builder.RegisterInstance(Mock.Of<IObjectManager>());
        builder.RegisterInstance(Mock.Of<IAutoRegistryFactory>());
        using var container = builder.Build();

        container.Resolve<AutoSyncRegistry>().AddField(AccessTools.Field(typeof(AddonOwnedThing), nameof(AddonOwnedThing.Count)));

        var assembly = container.Resolve<AutoSyncBuilder>().Build();

        Assert.Contains(assembly.GetTypes(), type => type.Name.Contains(nameof(AddonOwnedThing)));
    }
}
