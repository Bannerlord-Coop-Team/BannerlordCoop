using System;

namespace Coop.Api.Commands;

/// <summary>One argument a <see cref="ICoopCommand"/> takes, used to check the arguments and print its usage.</summary>
public interface IExpectedArgs
{
    /// <summary>The argument's name in the usage text, with no whitespace.</summary>
    string Name { get; }

    /// <summary>What the argument is for.</summary>
    string Description { get; }

    /// <summary>Whether the command fails without it. Required arguments come before optional ones.</summary>
    bool IsRequired { get; }
}

/// <inheritdoc cref="IExpectedArgs"/>
public sealed class ExpectedArgs : IExpectedArgs
{
    /// <summary>Describes one argument. <paramref name="name"/> and <paramref name="description"/> can't be blank.</summary>
    public ExpectedArgs(string name, string description, bool isRequired = true)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("An argument name is required.", nameof(name));
        if (string.IsNullOrWhiteSpace(description)) throw new ArgumentException("An argument description is required.", nameof(description));

        Name = name;
        Description = description;
        IsRequired = isRequired;
    }

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public string Description { get; }

    /// <inheritdoc/>
    public bool IsRequired { get; }
}
