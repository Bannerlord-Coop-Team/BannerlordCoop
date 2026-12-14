using GameInterface.AutoSync;
using System;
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

    private readonly AutoSyncRegistry registry = new AutoSyncRegistry();

    [Fact]
    public void AddField_ByName_FindsAPrivateField()
    {
        registry.AddField<Board>("total");

        var field = typeof(Board).GetField("total", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.Equal(field, Assert.Single(registry.Registrations[typeof(Board)].Fields).Value);
    }

    [Fact]
    public void AddField_ByMisspelledName_ThrowsNamingTheField()
    {
        var exception = Assert.Throws<MissingFieldException>(() => registry.AddField<Board>("totl"));

        Assert.Contains(nameof(Board), exception.Message);
        Assert.Contains("totl", exception.Message);
    }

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
}
