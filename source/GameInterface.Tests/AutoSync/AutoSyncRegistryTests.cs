using GameInterface.AutoSync;
using GameInterface.Registry.Auto;
using Moq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace GameInterface.Tests.AutoSync;

public class AutoSyncRegistryTests
{
    private class Board
    {
        private int total;

        public int Count { get; set; }

        public Board Next;
    }

    private readonly AutoSyncRegistry registry = new AutoSyncRegistry(Mock.Of<IAutoRegistryFactory>());

    [Fact]
    public void AddProperty_ByExpression_AddsTheProperty()
    {
        registry.AddProperty((Board board) => board.Count);

        var property = typeof(Board).GetProperty(nameof(Board.Count));
        Assert.Equal(property, Assert.Single(registry.Registrations[typeof(Board)].Properties).Value);
    }

    [Fact]
    public void AddField_SameFieldWithDifferentFlags_Throws()
    {
        registry.AddField<Board>("total");

        Assert.Throws<ArgumentException>(() => registry.AddField<Board>("total", debug: true));
    }

    [Fact]
    public void AddProperty_SamePropertyByExpressionThenName_Throws()
    {
        registry.AddProperty((Board board) => board.Count);

        Assert.Throws<ArgumentException>(() => registry.AddProperty<Board>(nameof(Board.Count), coalesce: true));
    }

    [Fact]
    public void AddField_ExpressionThatIsNotAFieldOfItsParameter_Throws()
    {
        Assert.Throws<ArgumentException>(() => registry.AddField((Board board) => board.Count));
        Assert.Throws<ArgumentException>(() => registry.AddField((Board board) => board.Next.Next));
    }

    // The field added before stays, though it's in the same type's entry.
    [Fact]
    public void AddAddonMembers_AddThrows_RemovesOnlyWhatItAdded()
    {
        var setter = typeof(Board).GetProperty(nameof(Board.Count)).SetMethod;
        registry.AddField<Board>("total");

        Assert.Throws<MissingFieldException>(() => registry.AddAddonMembers(() =>
        {
            registry.AddProperty((Board board) => board.Count);
            registry.AddTargetMethod(typeof(Board), setter);
            registry.AddField<Board>("totl");
        }));

        var item = registry.Registrations[typeof(Board)];
        Assert.Equal("total", Assert.Single(item.Fields).Value.Name);
        Assert.Empty(item.Properties);
        Assert.Empty(item.TargetMethods);
    }

    // The generated assembly can't compile or ignores each of these, so it has to fail here, where a coop addon's is skipped.
    [Theory]
    [InlineData(nameof(UnsupportedMembers.Set), "the only generic types it supports")]
    [InlineData(nameof(UnsupportedMembers.Nullable), "the only generic types it supports")]
    [InlineData(nameof(UnsupportedMembers.Nested), "it holds another collection")]
    [InlineData(nameof(UnsupportedMembers.ListArray), "it holds another collection")]
    [InlineData(nameof(UnsupportedMembers.Grid), "more than one dimension")]
    [InlineData(nameof(UnsupportedMembers.Global), "has no namespace")]
    [InlineData(nameof(UnsupportedMembers.Globals), "has no namespace")]
    public void AddField_UnsupportedType_ThrowsWithoutAddingIt(string field, string reason)
    {
        var exception = Assert.Throws<NotSupportedException>(() => registry.AddField<UnsupportedMembers>(field));

        Assert.Contains(reason, exception.Message);
        Assert.Empty(registry.Registrations);
    }

    [Fact]
    public void AddAddonMembers_StructProtobufCantSerialize_ThrowsOnlyForAnAddon()
    {
        var exception = Assert.Throws<NotSupportedException>(() => registry.AddAddonMembers(
            () => registry.AddField<UnsupportedMembers>(nameof(UnsupportedMembers.Struct))));

        Assert.Contains("needs [ProtoContract]", exception.Message);
        Assert.Empty(registry.Registrations);

        // Co-op's own members are added before its surrogates, so they skip the check once the addon's add is over.
        registry.AddField<UnsupportedMembers>(nameof(UnsupportedMembers.Struct));
        Assert.True(registry.Registrations.ContainsKey(typeof(UnsupportedMembers)));
    }

    // Harmony would throw for these when co-op patches, after every addon catch.
    [Theory]
    [InlineData(nameof(PatchTargets.Abstract), "it's abstract")]
    [InlineData(nameof(PatchTargets.Generic), "it's generic")]
    [InlineData(nameof(PatchTargets.Overloaded), "another method with that name")]
    public void AddAddonMembers_TargetMethodHarmonyCantFindOrPatch_Throws(string method, string reason)
    {
        var target = typeof(PatchTargets).GetMethods().First(candidate => candidate.Name == method);

        var exception = Assert.Throws<NotSupportedException>(() => registry.AddAddonMembers(
            () => registry.AddTargetMethod(typeof(PatchTargets), target)));

        Assert.Contains(reason, exception.Message);
        Assert.Empty(registry.Registrations);
    }

    // The generated code can't compile or patch these, which would stop the session after every addon catch.
    [Theory]
    [InlineData(nameof(UnsyncableMembers.StaticField), "it's static")]
    [InlineData(nameof(UnsyncableMembers.Constant), "it's static")]
    [InlineData(nameof(UnsyncableMembers.StaticProperty), "it's static")]
    [InlineData(nameof(UnsyncableMembers.WriteOnly), "it has no getter")]
    [InlineData(nameof(UnsyncableMembers.InitOnly), "its setter is init-only")]
    [InlineData("Item", "it's an indexer")]
    [InlineData(nameof(UnsyncableMembers.AbstractSetter), "its setter is abstract")]
    [InlineData(nameof(UnsyncableMembers.Unmanaged), "no registry manages it")]
    public void AddAddonMembers_MemberTheGeneratedCodeCantCompileOrPatch_Throws(string name, string reason)
    {
        var member = typeof(UnsyncableMembers)
            .GetMember(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Single();

        var exception = Assert.Throws<NotSupportedException>(() => registry.AddAddonMembers(() =>
        {
            if (member is FieldInfo field) registry.AddField(field);
            else registry.AddProperty((PropertyInfo)member);
        }));

        Assert.Contains(reason, exception.Message);
        Assert.Empty(registry.Registrations);
    }

    [Theory]
    [InlineData(typeof(PlainStruct), "it's a struct")]
    [InlineData(typeof(GlobalNamespaceBoard), "has no namespace")]
    [InlineData(typeof(GenericBoard<int>), "it's generic")]
    [InlineData(typeof(OtherMod.Board), "has the same class name")]
    public void AddField_UnsupportedClass_Throws(Type type, string reason)
    {
        registry.AddField<Board>("total");

        var exception = Assert.Throws<NotSupportedException>(() => registry.AddField(type.GetField("Count")));

        Assert.Contains(reason, exception.Message);
        Assert.Equal(typeof(Board), Assert.Single(registry.Registrations).Key);
    }

    private class UnsupportedMembers
    {
        public HashSet<int> Set;
        public int? Nullable;
        public List<List<int>> Nested;
        public List<int>[] ListArray;
        public int[,] Grid;
        public GlobalNamespaceBoard Global;
        public List<GlobalNamespaceBoard> Globals;
        public PlainStruct Struct;
    }

    private abstract class PatchTargets
    {
        public abstract void Abstract();

        public void Generic<T>()
        {
        }

        public void Overloaded()
        {
        }

        public void Overloaded(int count)
        {
        }
    }

    private abstract class UnsyncableMembers
    {
        public const int Constant = 1;
        public static int StaticField;
        public static int StaticProperty { get; set; }
        public int WriteOnly { set { } }
        public int InitOnly { get; init; }
        public int this[int index] { get => index; set { } }
        public abstract int AbstractSetter { get; set; }
        public Dictionary<int, Board> Unmanaged;
    }

    private struct PlainStruct
    {
        public int Count;
    }

    private class GenericBoard<T>
    {
        public int Count;
    }

    private static class OtherMod
    {
        public class Board
        {
            public int Count;
        }
    }
}
