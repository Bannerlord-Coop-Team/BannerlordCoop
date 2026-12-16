using GameInterface.AutoSync;
using System;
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

    private readonly AutoSyncRegistry registry = new AutoSyncRegistry();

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
    public void AddAllOrNone_AddThrows_RemovesOnlyWhatItAdded()
    {
        var setter = typeof(Board).GetProperty(nameof(Board.Count)).SetMethod;
        registry.AddField<Board>("total");

        Assert.Throws<MissingFieldException>(() => registry.AddAllOrNone(() =>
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
}
