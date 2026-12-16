using Autofac;
using GameInterface.AutoSync;
using GameInterface.AutoSync.Builders;
using GameInterface.Registry.Auto;
using GameInterface.Services.ObjectManager;
using HarmonyLib;
using Moq;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace GameInterface.Tests.AutoSync;

/// <summary>Stands in for a coop addon's own class, which lives in an assembly GameInterface doesnt reference.</summary>
public class AddonOwnedThing
{
    public int Count;
    // Moq stands in for another mod's assembly, named by the type itself, an array's element, a generic argument or a base type.
    public Mock Other;
    public AddonOwnedMock[] Others;
    public List<Mock> OtherList;
    public AddonOwnedMock OtherBase;
    public Mock OtherProperty { get; set; }
}

public class AddonOwnedMock : Mock<IObjectManager>
{
}

public class AutoSyncBuilderTests
{
    // The generated code names the synced type and its member's type, so the compilation needs both types' assemblies.
    [Theory]
    [InlineData(nameof(AddonOwnedThing.Count))]
    [InlineData(nameof(AddonOwnedThing.Other))]
    [InlineData(nameof(AddonOwnedThing.Others))]
    [InlineData(nameof(AddonOwnedThing.OtherList))]
    [InlineData(nameof(AddonOwnedThing.OtherBase))]
    [InlineData(nameof(AddonOwnedThing.OtherProperty))]
    public void Build_MemberNamingTypesFromUnreferencedAssemblies_Compiles(string member)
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

        var registry = container.Resolve<AutoSyncRegistry>();
        var property = typeof(AddonOwnedThing).GetProperty(member);
        if (property != null) registry.AddProperty(property);
        else registry.AddField(AccessTools.Field(typeof(AddonOwnedThing), member));

        var assembly = container.Resolve<AutoSyncBuilder>().Build();

        Assert.Contains(assembly.GetTypes(), type => type.Name.Contains(nameof(AddonOwnedThing)));
    }
}
